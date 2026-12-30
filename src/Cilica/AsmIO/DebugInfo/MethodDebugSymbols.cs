namespace Cilica.AsmIO;

using System.Reflection.Metadata;

public class MethodDebugSymbols
{
    public DebugSourceDocument? Document { get; init; }
    public List<SequencePoint> SequencePoints { get; init; } = [];
    public List<DebugLocalScope> LocalScopes { get; init; } = [];
    public MethodDef? StateMachineKickoffMethod { get; init; }

    /// <summary> Finds the last sequence point at or before <paramref name="offset"/>, or -1 if none exists. </summary>
    public int IndexOfSequencePoint(int offset)
    {
        var points = SequencePoints.AsSpan();
        int start = 0, end = points.Length;

        while (start < end) {
            int mid = (start + end) / 2;

            if (points[mid].Offset > offset) {
                end = mid;
            } else {
                start = mid + 1;
            }
        }
        return end - 1;
    }
}

/// <summary> A lexical scope in IL byte offsets. The end is exclusive and defaults to the end of the method. </summary>
public class DebugLocalScope
{
    public int StartOffset { get; init; }
    public int? EndOffset { get; init; }
    public List<DebugLocalVariable> Variables { get; init; } = [];
}

/// <param name="Index"> The slot in <see cref="ILMethodBody.Locals"/> after IL assembly. </param>
public readonly record struct DebugLocalVariable(int Index, string Name, LocalVariableAttributes Attributes = default);

public record struct SequencePoint
{
    public DebugSourceDocument Document { get; set; }
    public int Offset { get; set; }
    public int StartLine { get; set; }
    public int EndLine { get; set; }
    public ushort StartColumn { get; set; }
    public ushort EndColumn { get; set; }

    public bool IsHidden => StartLine == 0xfeefee;

    public static SequencePoint CreateHidden(DebugSourceDocument doc, int offset)
        => new() { Document = doc, StartLine = 0xfeefee, EndLine = 0xfeefee, Offset = offset };

    public static SequencePoint Create(DebugSourceLocation loc, int offset)
        => new() {
            Document = loc.Document,
            Offset = offset,
            StartLine = loc.StartLine,
            EndLine = loc.EndLine,
            StartColumn = loc.StartColumn,
            EndColumn = loc.EndColumn,
        };

        
    public readonly bool IsSameSourceRange(SequencePoint other)
    {
        return Document == other.Document && 
               StartLine == other.StartLine && EndLine == other.EndLine &&
               StartColumn == other.StartColumn && EndColumn == other.EndColumn;
    }

    public override string ToString()
        => $"IL_{Offset:X4}, " + (IsHidden ? "hidden" : $"{StartLine}:{StartColumn}-{EndLine}:{EndColumn} at '{Document}'");
}
