using SensorMonitor.Core.Models;
using SensorMonitor.Core.Sorting;

namespace SensorMonitor.Tests;

public class SortingTests
{
    public static IEnumerable<object[]> Algorithms() =>
        Enum.GetValues<SortAlgorithm>().Select(a => new object[] { a });

    private static void AssertSortsLikeReference(SortAlgorithm algo, int[] input)
    {
        int[] actual = (int[])input.Clone();
        int[] expected = (int[])input.Clone();
        Array.Sort(expected); // reference only, used in tests

        Sorter.Sort(algo, actual);

        Assert.Equal(expected, actual);
    }

    [Theory, MemberData(nameof(Algorithms))]
    public void EmptyArray(SortAlgorithm algo) =>
        AssertSortsLikeReference(algo, Array.Empty<int>());

    [Theory, MemberData(nameof(Algorithms))]
    public void SingleItem(SortAlgorithm algo) =>
        AssertSortsLikeReference(algo, new[] { 42 });

    [Theory, MemberData(nameof(Algorithms))]
    public void TwoItems(SortAlgorithm algo)
    {
        AssertSortsLikeReference(algo, new[] { 2, 1 });
        AssertSortsLikeReference(algo, new[] { 1, 2 });
    }

    [Theory, MemberData(nameof(Algorithms))]
    public void Duplicates(SortAlgorithm algo)
    {
        AssertSortsLikeReference(algo, new[] { 3, 1, 3, 2, 1, 3, 2, 2 });
        AssertSortsLikeReference(algo, new[] { 5, 5, 5, 5, 5 });
    }

    [Theory, MemberData(nameof(Algorithms))]
    public void AlreadySorted(SortAlgorithm algo) =>
        AssertSortsLikeReference(algo, Enumerable.Range(0, 200).ToArray());

    [Theory, MemberData(nameof(Algorithms))]
    public void ReverseSorted(SortAlgorithm algo) =>
        AssertSortsLikeReference(algo, Enumerable.Range(0, 200).Reverse().ToArray());

    [Theory, MemberData(nameof(Algorithms))]
    public void NegativesAndExtremes(SortAlgorithm algo) =>
        AssertSortsLikeReference(algo,
            new[] { 0, -5, int.MaxValue, int.MinValue, 7, -1, 0 });

    [Theory, MemberData(nameof(Algorithms))]
    public void RandomizedInputs(SortAlgorithm algo)
    {
        var rng = new Random(12345);
        foreach (int size in new[] { 3, 10, 57, 500 })
        {
            for (int round = 0; round < 10; round++)
            {
                int[] data = Enumerable.Range(0, size)
                    .Select(_ => rng.Next(-50, 50)) // small range => many duplicates
                    .ToArray();
                AssertSortsLikeReference(algo, data);
            }
        }
    }

    [Theory, MemberData(nameof(Algorithms))]
    public void CustomComparer_Descending(SortAlgorithm algo)
    {
        int[] data = { 4, 1, 3, 9, 2 };
        Sorter.Sort(algo, data, Comparer<int>.Create((a, b) => b.CompareTo(a)));
        Assert.Equal(new[] { 9, 4, 3, 2, 1 }, data);
    }

    [Theory, MemberData(nameof(Algorithms))]
    public void Strings(SortAlgorithm algo)
    {
        string[] data = { "pump3", "pump1", "pump2", "pump1" };
        Sorter.Sort(algo, data);
        Assert.Equal(new[] { "pump1", "pump1", "pump2", "pump3" }, data);
    }

    [Theory, MemberData(nameof(Algorithms))]
    public void NullArray_Throws(SortAlgorithm algo) =>
        Assert.Throws<ArgumentNullException>(() => Sorter.Sort<int>(algo, null!));

    [Theory, MemberData(nameof(Algorithms))]
    public void SortsReadingsByTime(SortAlgorithm algo)
    {
        var t0 = new DateTime(2026, 12, 8, 10, 0, 0);
        var readings = new[]
        {
            new Reading("pump1", t0.AddSeconds(30), 1.0, 40),
            new Reading("pump1", t0.AddSeconds(10), 2.0, 41),
            new Reading("pump1", t0.AddSeconds(20), 3.0, 42),
            new Reading("pump1", t0, 4.0, 43),
        };

        Sorter.Sort(algo, readings, Comparer<Reading>.Create((a, b) => a.Time.CompareTo(b.Time)));

        Assert.Equal(
            new[] { 4.0, 2.0, 3.0, 1.0 },
            readings.Select(r => r.Vibration).ToArray());
    }

    [Theory, MemberData(nameof(Algorithms))]
    public void Stability_MatchesDeclaredBehaviour(SortAlgorithm algo)
    {
        if (!Sorter.IsStable(algo))
            return; // Selection and Quick are documented as not stable.

        var rng = new Random(7);
        var items = Enumerable.Range(0, 300)
            .Select(i => (Key: rng.Next(0, 10), Order: i))
            .ToArray();

        Sorter.Sort(algo, items, Comparer<(int Key, int Order)>.Create((a, b) => a.Key.CompareTo(b.Key)));

        for (int i = 1; i < items.Length; i++)
        {
            Assert.True(items[i - 1].Key <= items[i].Key);
            if (items[i - 1].Key == items[i].Key)
                Assert.True(items[i - 1].Order < items[i].Order);
        }
    }

    [Fact]
    public void QuickSort_LargeSortedAndEqualInputs_DoNotOverflowStack()
    {
        int[] sorted = Enumerable.Range(0, 100_000).ToArray();
        QuickSort.Sort(sorted);
        Assert.True(sorted.SequenceEqual(Enumerable.Range(0, 100_000)));

        int[] equal = Enumerable.Repeat(1, 100_000).ToArray();
        QuickSort.Sort(equal);
        Assert.All(equal, x => Assert.Equal(1, x));
    }

    [Fact]
    public void InsertSorted_PlacesLateReadingInOrder_AfterEqualItems()
    {
        var list = new List<int> { 1, 3, 5, 5, 8 };

        InsertionSort.InsertSorted(list, 4);
        InsertionSort.InsertSorted(list, 5);
        InsertionSort.InsertSorted(list, 0);
        InsertionSort.InsertSorted(list, 99);

        Assert.Equal(new[] { 0, 1, 3, 4, 5, 5, 5, 8, 99 }, list);
    }
}