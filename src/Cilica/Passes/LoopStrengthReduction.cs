namespace Cilica.Passes;

using Cilica.Analysis;
using Cilica.IR.Utils;

/// <summary> Replaces array indexing inside for-loops with pointer-based loops. </summary>
public class LoopStrengthReduction : IMethodPass
{
    public MethodPassResult Run(MethodTransformContext ctx)
    {
        var loopAnalysis = ctx.GetAnalysis<LoopAnalysis>();
        var domTree = ctx.GetAnalysis<DominatorTree>();
        int numChanges = 0;

        foreach (var loop in loopAnalysis.Loops) {
            numChanges += RemoveDuplicatedCounters(loop, domTree, ctx.Logger);

            // Don't reduce loops with more than one body block, because the 
            // only benefit it has is in enabling vectorization.
            if (loop.NumBlocks <= 2 && ShapedLoopInfo.Parse(loop) is CountingLoopInfo countingLoop) {
                numChanges += ReduceLoop(countingLoop, domTree, ctx.Logger);
            }
        }
        return numChanges > 0 ? MethodInvalidations.DataFlow : 0;
    }

    // TODO: maybe move this out to a separate pass
    
    // Dumb duplicate IV elimination, if that's a thing.
    private int RemoveDuplicatedCounters(LoopInfo loop, DominatorTree domTree, ICompilationLogger logger)
    {
        var pred = loop.GetPredecessor();
        var latch = loop.GetLatch();

        // Check for canonical loop
        if (pred == null || latch == null) return 0;

        var phis = new List<(PhiInst Phi, Value StartVal, BinaryInst UpdatedVal)>();

        foreach (var phi in loop.Header.Phis()) {
            var startVal = phi.GetValue(pred);
            var updatedVal = phi.GetValue(latch);

            if (phi.NumArgs == 2 && updatedVal is BinaryInst { Op: BinaryOp.Add } updatedValI && updatedValI.Left == phi) {
                phis.Add((phi, startVal, updatedValI));
            }
        }

        // The loops below are quadratic, bail out if there are too many phis.
        if (phis.Count < 2 || phis.Count > 12) return 0;
        int numChanges = 0;

        for (int i = 0; i < phis.Count; i++) {
            for (int j = 0; j < phis.Count; j++) {
                var (a, b) = (phis[i], phis[j]);
                if (i == j || a.Phi.ResultType != b.Phi.ResultType) continue;
                if (!a.StartVal.Equals(b.StartVal)) continue;
                if (!a.UpdatedVal.Right.Equals(b.UpdatedVal.Right)) continue;

                if (domTree.Dominates(b.UpdatedVal, a.UpdatedVal)) {
                    logger.Trace($"Eliminated duplicate induction variable '{a.Phi}' in '{loop.Header}' using '{b.Phi}'.");
                    a.Phi.ReplaceWith(b.Phi);
                    phis.RemoveAt(i--);
                    numChanges++;
                    break;
                }
            }
        }

        return numChanges;
    }

    private int ReduceLoop(CountingLoopInfo loop, DominatorTree dominators, ICompilationLogger logger)
    {
        // Strength-reducing array indexes in backward loops is not trivial, as the GC
        // doesn't update refs pointing outside an object when compacting the heap.
        // Details: https://github.com/dotnet/runtime/pull/75857#discussion_r974661744
        if (!loop.IsCanonical || loop.Header.HasGuards) return 0;

        int numChanges = HoistArrayBound(loop, dominators) ? 1 : 0;
        if (numChanges != 0) logger.Trace($"Hoisted loop bound '{loop.End}' from '{loop.Header}' to '{loop.PreHeader}'.");
        var indexedAccs = new Dictionary<Value, List<Instruction>>();

        foreach (var user in loop.Counter.Users()) {
            // Only the body is dominated by the successful bounds comparison.
            if (user.Block == loop.Header || !loop.Contains(user.Block)) continue;
            var source = user switch {
                ArrayAddrInst { IsCasting: false, RequiresVarianceCheck: false } addr
                    when addr.InBounds || loop.IsInvariant(loop.End) && IsBoundedByArrayLen(addr, loop, dominators) => addr.Array,
                CallInst { Method.Name: "get_Item", NumArgs: 2 } call
                    when IsSpanMethod(call.Method) && IsBoundedBySpanLen(call, loop.ExitCondition) => call.Args[0],
                _ => null
            };
            if (source != null && loop.IsInvariant(source)) (indexedAccs.GetOrAddRef(source) ??= new()).Add(user);
        }

        foreach (var (source, addrs) in indexedAccs) {
            bool isSpan = addrs[0] is CallInst;
            if (isSpan) {
                var length = (CallInst)loop.End;
                if (!loop.CanHoistBoundRead(length) || !HasStableSpanView(source, loop, length, dominators)) continue;
                if (!loop.IsInvariant(length)) length.MoveBefore(loop.PreHeader.Last);
            }

            // A range guard can prove only a prefix is in bounds. Keep the integer
            // comparison for such loops, since a signed prefix bound can be negative.
            bool shouldCreateIV = indexedAccs.Count == 1 && addrs.Count == 1 && loop.Counter.NumUses == 3 &&
                (isSpan || loop.ExitCondition.Op == CompareOp.Slt && loop.IsInvariant(loop.End) &&
                    ArrayBoundsFacts.IsLengthBound(loop.End, source, loop.PreHeader, dominators, exact: true));

            var builder = new IRBuilder(loop.PreHeader);
            var (startPtr, _) = CreateGetDataPtrRange(builder, source, getCount: false);
            numChanges++;

            if (shouldCreateIV) {
                // In a two-block array loop the body is also the latch.
                // PreHeader:
                //   T& startPtr = call MemoryMarshal::GetArrayDataReference<T>(array)
                //   T& endPtr = lea startPtr + (nint)bound * sizeof(T)
                //   goto Header
                // Header:
                //   T& currPtr = phi [PreHeader: startPtr], [Latch: nextPtr]
                //   goto (icmp.ult currPtr, endPtr) ? Latch : Exit
                // Latch:
                //   ... use currPtr for the address of array[index] ...
                //   T& nextPtr = lea currPtr + sizeof(T)
                //   goto Header
                var currPtr = loop.Header.InsertPhi(startPtr.ResultType).SetName("lsr_ptr");

                // Reuse the original bound so its evaluation and any exception stay ordered.
                var endPtr = builder.CreatePtrOffset(startPtr, loop.End);
                loop.ExitCondition.ReplaceWith(new CompareInst(CompareOp.Ult, currPtr, endPtr), insertIfInst: true);
                builder.SetPosition(loop.Latch);
                currPtr.AddArg((loop.PreHeader, startPtr), (loop.Latch, builder.CreatePtrIncrement(currPtr)));

                addrs[0].ReplaceWith(currPtr);
                logger.Trace($"Reduced indexing of '{source}' in '{loop.Header}' to pointer induction '{currPtr}'.");
            } else {
                // Inline index calls with LEAs
                foreach (var addr in addrs) {
                    Debug.Assert(addr is ArrayAddrInst or CallInst);

                    builder.SetPosition(addr, InsertionDir.Before);
                    addr.ReplaceWith(builder.CreatePtrOffset(startPtr, addr.Operands[1]));
                }

                logger.Trace($"Replaced indexing of '{source}' in '{loop.Header}' with pointer offsets.");
            }
        }

        if (loop.Counter.NumUses == 1 && loop.UpdatedCounter.NumUses == 1) {
            loop.UpdatedCounter.Remove();
            loop.Counter.Remove();
        }
        return numChanges;
    }

    private static bool HoistArrayBound(CountingLoopInfo loop, DominatorTree dominators)
    {
        // The bounding array need not be indexed by the body. Hoist its length
        // even when no accesses can be reduced until runtime bounds guards exist.
        if (loop.GetSourceArray() == null ||
            !loop.HasKnownTripCount(dominators, loop.PreHeader.Last) ||
            loop.End is not ConvertInst { Value: CilIntrinsic.ArrayLen length } bound ||
            bound.Block != loop.Header) {
            return false;
        }

        // Hoist conv(arrlen) together with the length read if both are in the header.
        if (length.Block == loop.Header) length.MoveBefore(loop.PreHeader.Last);
        bound.MoveBefore(loop.PreHeader.Last);
        return true;
    }

    // TODO: Get rid of this once have range-analysis and InBounds metadata
    private static bool IsBoundedByArrayLen(ArrayAddrInst addr, CountingLoopInfo loop, DominatorTree dominators)
    {
        var exitCond = loop.ExitCondition;
        // exitCond is cmp.slt ($index, $array.Length)
        return exitCond.Op is CompareOp.Slt &&
               exitCond.Left == addr.Index &&
               ArrayBoundsFacts.IsLengthBound(exitCond.Right, addr.Array, loop.PreHeader, dominators);
    }
    private static bool IsBoundedBySpanLen(CallInst getItemCall, CompareInst exitCond)
    {
        // exitCond is cmp.slt ($index, $span.Length)
        return exitCond.Op is CompareOp.Slt &&
               exitCond.Left == getItemCall.Args[1] &&
               exitCond.Right is CallInst { Method.Name: "get_Length", NumArgs: 1 } bound &&
               bound.Args[0] == getItemCall.Args[0] && IsSpanMethod(bound.Method);
    }

    // Reassigning a span can change both its length and its base reference.
    // The hoisted length and every indexed access must use the same view.
    private static bool HasStableSpanView(Value source, CountingLoopInfo loop, CallInst length, DominatorTree dominators)
    {
        // An unescaped local cannot be reassigned by unrelated calls or stores.
        if (source is LocalSlot slot && slot.Uses().All(use => use.OperIndex == 0 &&
            (use.Parent is LoadInst || IsAccessor(use.Parent) ||
             use.Parent is StoreInst store && !loop.Contains(store.Block) && dominators.Dominates(store, length)))) {
            return true;
        }

        // A byref may alias another argument. Keep read-only traversals eligible
        // when nothing can write the view between the length and element reads.
        if (length.Block == loop.PreHeader) {
            for (var inst = length.Next; inst != null; inst = inst.Next) {
                if (MayChangeView(inst)) return false;
            }
        } else if (length.Block != loop.Header) {
            return false;
        }
        foreach (var block in loop.Blocks) {
            if (block.NonPhis().Any(MayChangeView)) return false;
        }
        return true;

        static bool IsAccessor(Instruction inst) =>
            inst is CallInst { Method.Name: "get_Length" or "get_Item" or "GetPinnableReference" } call && IsSpanMethod(call.Method);

        static bool MayChangeView(Instruction inst) => inst.MayWriteToMemory && !IsAccessor(inst);
    }
    private static bool IsSpanMethod(MethodDesc method)
    {
        return method.DeclaringType.IsCorelibType() && 
               method.DeclaringType.Name is "Span`1" or "ReadOnlySpan`1";
    }
    
    /// <summary>
    /// Builds a sequence accessing the underlying ref and count from <paramref name="source"/>, assuming its type is one of:
    /// <see cref="ArrayType"/>, <see cref="string"/>, or a byref to a runtime span.
    /// </summary>
    /// <remarks>
    /// The returned count type may be either int or nint.
    /// </remarks>
    public static (Value BasePtr, Value Count) CreateGetDataPtrRange(IRBuilder builder, Value source, bool getCount = true)
    {
        var (basePtr, count) = source.ResultType switch {
            ArrayType => (
                CreateGetArrayDataRef(builder, source) as Value,
                getCount ? builder.CreateArrayLen(source) : null as Value
            ),
            TypeDesc { Kind: TypeKind.String } => (
                builder.CreateCallVirt("GetPinnableReference", source),
                getCount ? builder.CreateCallVirt("get_Length", source) : null
            ),
            PointerType { ElemType: { Name: "Span`1" or "ReadOnlySpan`1" } type } when type.IsCorelibType() => (
                builder.CreateCallVirt("GetPinnableReference", source),
                getCount ? builder.CreateCallVirt("get_Length", source) : null
            ),
            _ => throw new NotSupportedException("The source does not expose a supported contiguous storage contract")
        };

        return (basePtr, count!);

        static CallInst CreateGetArrayDataRef(IRBuilder builder, Value source)
        {
            var elemType = ((ArrayType)source.ResultType).ElemType;
            var T0 = GenericParamType.GetUnboundM(0);

            var m_GetArrayDataRef = builder.Resolver
                .Import(typeof(System.Runtime.InteropServices.MemoryMarshal))
                .FindMethod("GetArrayDataReference", new MethodSig(T0.CreateByref(), new TypeSig[] { T0.CreateArray() }, numGenPars: 1))
                .GetSpec([elemType]);

            return builder.CreateCall(m_GetArrayDataRef, source);
        }
    }
}
