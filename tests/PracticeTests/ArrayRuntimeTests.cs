namespace Cilica.PracticeTests;

using Cilica.Attributes;
using System.Runtime.CompilerServices;

[Optimize]
public class ArrayRuntimeTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(17)]
    public void StoredInductionValuesRemainSequential(int count)
    {
        Assert.Equal(Enumerable.Range(1, count), CreateSequence(count));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int[] CreateSequence(int count)
    {
        var values = new int[count];
        for (int i = 0; i < values.Length; i++) values[i] = i + 1;
        return values;
    }

    [Fact]
    public void CovariantArrayReadsRemainValidAcrossMutation()
    {
        object[] values = new string[] { "first" };
        var result = ReadAroundMutation(values, () => values[0] = "second");

        Assert.Equal("first", result.Before);
        Assert.Equal("second", result.After);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (object Before, object After) ReadAroundMutation(object[] values, Action mutate)
    {
        var before = values[0];
        mutate();
        return (before, values[0]);
    }

    [Fact]
    public void GenericArrayStoresInvalidateConcreteReads()
    {
        int[] values = [42];
        Assert.Equal(42, ClearAndMeasure(values, values));
        Assert.Equal(0, values[0]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ClearAndMeasure<T>(int[] values, T[] target)
    {
        int before = values[0];
        target[0] = default!;
        return before - values[0];
    }

    [Fact]
    public void WritableArrayReferencesCheckTheActualElementType()
    {
        object[] values = new string[] { "before" };
        Assert.Throws<ArrayTypeMismatchException>(() => ReadThroughRef(values));
        Assert.Throws<ArrayTypeMismatchException>(() => WriteThroughRef(values));
        Assert.Equal("before", values[0]);
        StoreStrings(values);
        Assert.Equal("four", values[0]);
        ClearFirst(values);
        Assert.Null(values[0]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ClearFirst<T>(T[] values) => values[0] = default!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object ReadThroughRef(object[] values)
    {
        ref object item = ref values[0];
        return item;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void WriteThroughRef(object[] values)
    {
        ref object item = ref values[0];
        item = "after";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void StoreStrings(object[] values)
    {
        values[0] = "one";
        values[0] = "two";
        values[0] = "three";
        values[0] = "four";
    }

    [Fact]
    public void ArrayLengthThrowsBeforeInterveningWrites()
    {
        int visits = 0;
        Assert.Throws<NullReferenceException>(() => Sum(null!, ref visits));
        Assert.Equal(0, visits);
        Assert.Equal(6, Sum([1, 2, 3], ref visits));
        Assert.Equal(1, visits);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Sum(int[] values, ref int visits)
    {
        int count = values.Length;
        visits++;
        int sum = 0;
        for (int i = 0; i < count; i++) sum += values[i];
        return sum;
    }

    [Fact]
    public void SpanAccessesObserveReassignmentThroughAliases()
    {
        Span<int> values = new[] { 1, 2, 3 };
        Assert.Equal(12, SumAndReplace(ref values, ref values, new[] { 4, 5, 6 }));
        Assert.Throws<IndexOutOfRangeException>(() => SumWithSavedBound(new[] { 1, 2, 3 }, new[] { 4 }));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumAndReplace(ref Span<int> values, ref Span<int> alias, Span<int> replacement)
    {
        int sum = 0;
        for (int i = 0; i < values.Length; i++) {
            sum += values[i];
            alias = replacement;
        }
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumWithSavedBound(Span<int> values, Span<int> replacement)
    {
        int count = values.Length;
        values = replacement;
        int sum = 0;
        for (int i = 0; i < count; i++) sum += values[i];
        return sum;
    }

    [Fact]
    public void ConvertedBoundsRetainArrayChecks()
    {
        Assert.Throws<IndexOutOfRangeException>(() => SumConvertedLength(new int[128]));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumConvertedLength(int[] values)
    {
        int count = unchecked((ushort)(sbyte)values.Length);
        int sum = 0;
        for (int i = 0; i < count; i++) sum += values[i];
        return sum;
    }

    [Theory]
    [InlineData(1L << 41)]
    [InlineData(3L << 40)]
    public void LongInductionStepsKeepTheirFullWidth(long end)
    {
        int count = 0;
        for (long i = 0; i < end; i += 1L << 40) count++;
        Assert.Equal(end >> 40, count);
    }
}
