namespace Cilica.PracticeTests;

using Cilica.Attributes;
using System.Runtime.CompilerServices;

[Optimize]
public class LinqRuntimeTests
{
    [Fact]
    public void SlicingAProjectionPreservesSelectorCalls()
    {
        int[] input = [0, 1, 2, 3, 4];
        var visits = new List<int>();
        var output = input.Select(x => { visits.Add(x); return 12 / x; }).Skip(1).Take(3).Skip(1).ToArray();
        Assert.Equal(new[] { 6, 4 }, output);
        Assert.Equal(new[] { 2, 3 }, visits);
        Assert.Equal(12, Enumerable.Range(0, 5).Select(x => 12 / x).Skip(1).First());

        visits.Clear();
        int first = input.Select((x, i) => { visits.Add(i); return x + i; }).Skip(2).First();
        Assert.Equal(4, first);
        Assert.Equal(new[] { 0, 1, 2 }, visits);
    }

    [Fact]
    public void SkipDoesNotReadDiscardedItems()
    {
        var source = new ObservedSequence();
        Assert.Equal(2, source.Skip(1).First());
        Assert.Equal(new[] { 2 }, source.Reads);
        Assert.True(source.Disposed);

        source = new ObservedSequence();
        Assert.Equal(10, source.Skip(1).Where(x => x > 1).Sum(x => x * 2));
        Assert.Equal(new[] { 2, 3 }, source.Reads);
        Assert.True(source.Disposed);
    }

    [Fact]
    public void TypedCastAndOfTypeUseGenericEnumeration()
    {
        Assert.Equal(1, new ObservedSequence().Cast<int>().First());
        Assert.Equal(1, new ObservedSequence().OfType<int>().First());
    }

    [Fact]
    public void AggregateDisposesBeforeInvokingResultSelector()
    {
        var source = new ObservedSequence();
        int result = source.Aggregate(0, (sum, x) => sum + x, sum => source.Disposed ? sum : -1);
        Assert.Equal(6, result);
    }

    [DoNotOptimize]
    sealed class ObservedSequence : IEnumerable<int>, IEnumerator<int>
    {
        int _position;
        public readonly List<int> Reads = new();
        public bool Disposed;
        public int Current { get { Reads.Add(_position); return _position; } }
        object System.Collections.IEnumerator.Current => Current;
        public IEnumerator<int> GetEnumerator() => this;
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => new[] { -1 }.GetEnumerator();
        public bool MoveNext() => ++_position <= 3;
        public void Dispose() => Disposed = true;
        public void Reset() => throw new NotSupportedException();
    }

    [Fact]
    public void FirstOrDefaultAcceptsADelegateAsTheDefaultValue()
    {
        Func<int, int>[] empty = [];
        Assert.Equal(6, empty.FirstOrDefault(x => x + 5)!(1));
    }

    [Fact]
    public void NullSequenceReturnedByAnOperatorIsValidated()
    {
        int[][] arrays = [];
        Assert.Equal("source", Assert.Throws<ArgumentNullException>(() => SumLast(arrays)).ParamName);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumLast(int[][] arrays) => arrays.LastOrDefault()!.Sum(x => x);

    [Fact]
    public void ArrayCastsUseTheRuntimeGenericSequence()
    {
        Assert.Equal(uint.MaxValue, FirstCast<uint>([-1]));
        Assert.Equal(uint.MaxValue, FirstOfType<uint>([-1]));
        object[] values = ["skip", 42];
        Assert.Equal(42, values.Cast<int>().Skip(1).First());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T FirstCast<T>(int[] values) => values.Cast<T>().First();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T FirstOfType<T>(int[] values) => values.OfType<T>().First();

    [Theory]
    [InlineData(0, false)]
    [InlineData(17, false)]
    [InlineData(65, true)]
    public void CountsUseScalarComparisonSemantics(int length, bool include)
    {
        var items = new sbyte[length];
        Array.Fill(items, (sbyte)-1);
        Assert.Equal(0, CountEqual(items, byte.MaxValue));
        Assert.Equal(include ? length : 0, CountIf(new int[length], include));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int CountEqual(sbyte[] items, byte expected) => items.Count(item => item == expected);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int CountIf(int[] items, bool include) => items.Count(_ => include);

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void MaterializedArraysShareEmptyStorage(int count)
    {
        var source = Enumerable.Range(1, count).ToArray();
        var first = source.Select(value => value * 2).ToArray();
        var second = source.Select(value => value * 2).ToArray();
        Assert.Equal(source.Select(value => value * 2), first);
        if (count == 0) {
            Assert.Same(Array.Empty<int>(), first);
            Assert.Same(first, second);
            Assert.Same(first, source.Where(value => value > 0).ToArray());
            Assert.Same(first, Enumerable.Range(1, 3).Take(count).ToArray());
        } else {
            Assert.NotSame(first, second);
        }
    }

    [Fact]
    public void GenericEnumerableSourcesSupportReferenceAndValueTypes()
    {
        Assert.Equal(new[] { 1 }, TakeFirst<List<int>, int>([1, 2]));
        Assert.Equal(new[] { "first" }, TakeFirst<string[], string>(["first", "second"]));
        Assert.Equal(new[] { 3 }, TakeFirst<ArraySegment<int>, int>(new(new[] { 3, 4 })));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T[] TakeFirst<TCollection, T>(TCollection source) where TCollection : IEnumerable<T>
        => source.Take(1).ToArray();

    [Fact]
    public void NullableEnumerableSourcesUseTheirBoxedUnderlyingValue()
    {
        Assert.Equal(new[] { 7 }, TakeFirstNullable(new ArraySegment<int>(new[] { 7, 8 })));
        Assert.Throws<ArgumentNullException>(() => TakeFirstNullable(null));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int[] TakeFirstNullable(ArraySegment<int>? source)
    {
        IEnumerable<int>? sequence = source;
        return sequence!.Take(1).ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void AggregateUsesItsDeclaredAccumulatorType(int count)
    {
        int[] values = Enumerable.Range(1, count).ToArray();
        IEnumerable<int> seed = new List<int> { 9 };
        var result = values.Aggregate(seed, (accumulator, value) => accumulator.Append(value));
        int total = values.Aggregate(seed, (accumulator, value) => accumulator.Append(value), accumulator => accumulator.Sum());
        string? text = values.Aggregate<int, string?>(null, (accumulator, value) => (accumulator ?? "") + "x");

        Assert.Equal(count + 1, result.Count());
        Assert.Equal(9, result.First());
        Assert.Equal(9 + count * (count + 1) / 2, total);
        Assert.Equal(count == 0 ? null : new string('x', count), text);
    }

    [Fact]
    public void SeedlessAggregateAcceptsCovariantSources()
    {
        string[] values = ["Alpha", "Beta"];
        object result = values.Aggregate<object>((accumulator, value) => value.ToString()!.Length);

        Assert.Equal(4, result);
    }

    [Fact]
    public void FlattenedAggregatesPreserveAccumulatorTypesAcrossSkippedItems()
    {
        int[][] chunks = [[1, 2], [], [3]];
        var result = chunks.SelectMany(chunk => chunk).Where(value => value != 2)
            .Aggregate((IEnumerable<int>)new List<int> { 9 }, (accumulator, value) => accumulator.Append(value));

        Assert.Equal(new[] { 9, 1, 3 }, result);
    }

    [Fact]
    public void ToDictionaryDistinguishesComparersFromElementSelectors()
    {
        string[] source = ["Alpha", "Beta"];
        var comparer = StringComparer.OrdinalIgnoreCase;
        var values = source.ToDictionary(value => value, comparer);
        var lengths = source.ToDictionary(value => value, value => value.Length, comparer);
        var defaultComparer = source.ToDictionary(value => value, (IEqualityComparer<string>?)null);

        Assert.Same(comparer, values.Comparer);
        Assert.Equal("Alpha", values["ALPHA"]);
        Assert.Equal(4, lengths["BETA"]);
        Assert.Equal("Alpha", defaultComparer["Alpha"]);
        Assert.False(defaultComparer.ContainsKey("ALPHA"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ToDictionaryValidatesNullSelectorsBeforeEnumeration(int count)
    {
        int[] source = Enumerable.Range(0, count).ToArray();

        Assert.Equal("keySelector", Assert.Throws<ArgumentNullException>(
            () => source.ToDictionary((Func<int, int>)null!)).ParamName);
        Assert.Equal("elementSelector", Assert.Throws<ArgumentNullException>(
            () => source.ToDictionary(value => value, (Func<int, int>)null!)).ParamName);
        Assert.Equal("keySelector", Assert.Throws<ArgumentNullException>(
            () => source.ToDictionary((Func<int, int>)null!, (Func<int, int>)null!)).ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void QueriesValidateNullDelegatesBeforeEnumeration(int count)
    {
        int[] source = Enumerable.Range(0, count).ToArray();

        Assert.Equal("selector", Assert.Throws<ArgumentNullException>(
            () => source.Select((Func<int, int, int>)null!).ToArray()).ParamName);
        Assert.Equal("predicate", Assert.Throws<ArgumentNullException>(
            () => source.Where((Func<int, bool>)null!).ToArray()).ParamName);
        Assert.Equal("func", Assert.Throws<ArgumentNullException>(
            () => source.Aggregate(0, (Func<int, int, int>)null!)).ParamName);
        Assert.Equal("resultSelector", Assert.Throws<ArgumentNullException>(
            () => source.Aggregate(0, (sum, value) => sum + value, (Func<int, int>)null!)).ParamName);
    }

    [Fact]
    public void ToDictionaryAcceptsKeyValuePairsAndTuples()
    {
        KeyValuePair<string, int>[] pairs = [new("Alpha", 1), new("Beta", 2)];
        (string, int)[] tuples = [("Alpha", 1), ("Beta", 2)];
        var pairValues = pairs.ToDictionary();
        var tupleValues = tuples.ToDictionary();
        var pairsWithComparer = pairs.ToDictionary(StringComparer.OrdinalIgnoreCase);
        var tuplesWithComparer = tuples.ToDictionary(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(1, pairValues["Alpha"]);
        Assert.Equal(2, tupleValues["Beta"]);
        Assert.Equal(1, pairsWithComparer["ALPHA"]);
        Assert.Equal(2, tuplesWithComparer["BETA"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(17)]
    public void SharedQueriesRetainEveryConsumer(int count)
    {
        int visits = 0;
        var query = Enumerable.Range(0, count)
            .Select(value => { visits++; return value * 2; })
            .Where(value => value % 4 == 0);

        Assert.Equal((count + 1) / 2, MaterializeSharedQuery(query).Length);
        Assert.True(query.All(value => value % 4 == 0));
        Assert.Equal(0, query.SingleOrDefault(value => value == 0));
        Assert.True(query.All(value => value >= 0));
        Assert.Equal(count * 4, visits);
    }

    [DoNotOptimize, MethodImpl(MethodImplOptions.NoInlining)]
    static int[] MaterializeSharedQuery(IEnumerable<int> source) => source.ToArray();
}
