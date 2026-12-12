using SensorMonitor.Core.Sorting;
using SensorMonitor.Core.Windowing;

namespace SensorMonitor.Tests;

public class WindowStatisticsTests
{
    public static IEnumerable<object[]> Algorithms() =>
        Enum.GetValues<SortAlgorithm>().Select(a => new object[] { a });

    [Theory, MemberData(nameof(Algorithms))]
    public void Median_of_odd_count_is_the_middle_value(SortAlgorithm algo) =>
        Assert.Equal(2.0, WindowStatistics.Median(new[] { 3.0, 1.0, 2.0 }, algo));

    [Theory, MemberData(nameof(Algorithms))]
    public void Median_of_even_count_is_the_average_of_the_two_middle_values(SortAlgorithm algo) =>
        Assert.Equal(2.5, WindowStatistics.Median(new[] { 4.0, 1.0, 3.0, 2.0 }, algo));

    [Fact]
    public void Median_of_realistic_vibration_values() =>
        Assert.Equal(38.9, WindowStatistics.Median(new[] { 34.5, 60.0, 38.9 }), 9);

    [Fact]
    public void Percentile_uses_linear_interpolation()
    {
        Assert.Equal(1.75, WindowStatistics.Percentile(new[] { 1.0, 2, 3, 4 }, 25), 9);
        Assert.Equal(9.1, WindowStatistics.Percentile(Enumerable.Range(1, 10).Select(i => (double)i), 90), 9);
        Assert.Equal(95.05, WindowStatistics.Percentile(Enumerable.Range(1, 100).Select(i => (double)i), 95), 9);
    }

    [Fact]
    public void Percentile_0_and_100_are_min_and_max()
    {
        var data = new[] { 5.0, 1.0, 9.0, 3.0 };
        Assert.Equal(1.0, WindowStatistics.Percentile(data, 0));
        Assert.Equal(9.0, WindowStatistics.Percentile(data, 100));
    }

    [Fact]
    public void Single_value_window_returns_that_value()
    {
        Assert.Equal(7.0, WindowStatistics.Median(new[] { 7.0 }));
        Assert.Equal(7.0, WindowStatistics.Percentile(new[] { 7.0 }, 95));
    }

    [Fact]
    public void Compute_returns_all_statistics()
    {
        var s = WindowStatistics.Compute(new[] { 4.0, 1.0, 3.0, 2.0 }, percentile: 90);

        Assert.Equal(4, s.Count);
        Assert.Equal(1.0, s.Min);
        Assert.Equal(4.0, s.Max);
        Assert.Equal(2.5, s.Mean, 9);
        Assert.Equal(2.5, s.Median, 9);
        Assert.Equal(90, s.PercentileRank);
        Assert.Equal(3.7, s.PercentileValue, 9);
    }

    [Fact]
    public void Input_is_not_modified()
    {
        var data = new[] { 3.0, 1.0, 2.0 };
        WindowStatistics.Compute(data);
        Assert.Equal(new[] { 3.0, 1.0, 2.0 }, data);
    }

    [Fact]
    public void All_five_sorts_give_identical_statistics()
    {
        var rng = new Random(2026);
        var data = Enumerable.Range(0, 300).Select(_ => rng.NextDouble() * 100).ToArray();

        var expected = WindowStatistics.Compute(data, 95, SortAlgorithm.Merge);
        foreach (var algo in Enum.GetValues<SortAlgorithm>())
            Assert.Equal(expected, WindowStatistics.Compute(data, 95, algo));
    }

    [Fact]
    public void Empty_window_is_rejected() =>
        Assert.Throws<ArgumentException>(() => WindowStatistics.Median(Array.Empty<double>()));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Non_finite_values_are_rejected(double bad) =>
        Assert.Throws<ArgumentException>(() => WindowStatistics.Median(new[] { 1.0, bad }));

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    [InlineData(double.NaN)]
    public void Invalid_percentile_is_rejected(double p) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowStatistics.Percentile(new[] { 1.0, 2.0 }, p));
}

public class LateArrivalWindowTests
{
    private sealed record Sample(DateTime Time, double Value);

    private static readonly DateTime T0 = new(2026, 12, 12, 10, 0, 0);

    private static Sample S(double seconds, double value = 0) => new(T0.AddSeconds(seconds), value);

    private static LateArrivalWindow<Sample> Make(LateArrivalOptions? options = null) =>
        new(s => s.Time, options);

    private static double[] Seconds(LateArrivalWindow<Sample> w) =>
        w.Snapshot().Select(s => (s.Time - T0).TotalSeconds).ToArray();

    [Fact]
    public void In_order_readings_are_appended()
    {
        var w = Make();
        Assert.Equal(AddOutcome.Appended, w.Add(S(0)));
        Assert.Equal(AddOutcome.Appended, w.Add(S(1)));
        Assert.Equal(AddOutcome.Appended, w.Add(S(2)));

        Assert.Equal(new[] { 0.0, 1, 2 }, Seconds(w));
        Assert.Equal(0, w.ReorderedCount);
    }

    [Fact]
    public void Late_reading_is_inserted_in_sorted_position()
    {
        var w = Make(new LateArrivalOptions { MaxLateness = TimeSpan.FromSeconds(5) });
        w.Add(S(0));
        w.Add(S(10));
        w.Add(S(20));

        Assert.Equal(AddOutcome.Reordered, w.Add(S(15))); // exactly 5 s late: accepted

        Assert.Equal(new[] { 0.0, 10, 15, 20 }, Seconds(w));
        Assert.Equal(1, w.ReorderedCount);
        Assert.Equal(0, w.DroppedCount);
    }

    [Fact]
    public void Reading_later_than_max_lateness_is_dropped()
    {
        var w = Make(new LateArrivalOptions { MaxLateness = TimeSpan.FromSeconds(5) });
        w.Add(S(0));
        w.Add(S(20));

        Assert.Equal(AddOutcome.DroppedTooLate, w.Add(S(10)));

        Assert.Equal(new[] { 0.0, 20 }, Seconds(w));
        Assert.Equal(1, w.DroppedCount);
        Assert.Equal(0, w.ReorderedCount);
    }

    [Fact]
    public void Equal_timestamps_keep_arrival_order()
    {
        var w = Make(new LateArrivalOptions { MaxLateness = TimeSpan.FromSeconds(15) });
        w.Add(S(0, value: 1));
        w.Add(S(10, value: 3));
        w.Add(S(0, value: 2)); // late, same time as the first one

        Assert.Equal(new[] { 1.0, 2, 3 }, w.Snapshot().Select(s => s.Value).ToArray());
    }

    [Fact]
    public void Old_readings_leave_the_window()
    {
        var w = Make(new LateArrivalOptions { WindowSpan = TimeSpan.FromSeconds(10) });
        w.Add(S(0));
        w.Add(S(5));
        w.Add(S(20)); // 20 - 0 and 20 - 5 are both more than 10 s

        Assert.Equal(new[] { 20.0 }, Seconds(w));
    }

    [Fact]
    public void Reading_exactly_at_the_span_boundary_stays()
    {
        var w = Make(new LateArrivalOptions { WindowSpan = TimeSpan.FromSeconds(10) });
        w.Add(S(0));
        w.Add(S(10));

        Assert.Equal(new[] { 0.0, 10 }, Seconds(w));
    }

    [Fact]
    public void Capacity_removes_the_oldest_readings()
    {
        var w = Make(new LateArrivalOptions { Capacity = 3 });
        for (var i = 0; i < 5; i++) w.Add(S(i));

        Assert.Equal(3, w.Count);
        Assert.Equal(new[] { 2.0, 3, 4 }, Seconds(w));
    }

    [Fact]
    public void Stats_come_from_the_sorted_window_including_late_readings()
    {
        var w = Make(new LateArrivalOptions { MaxLateness = TimeSpan.FromSeconds(10) });
        w.Add(S(0, 10));
        w.Add(S(1, 20));
        w.Add(S(3, 40));

        Assert.Equal(20.0, w.GetStats(s => s.Value)!.Value.Median); // before the late reading

        w.Add(S(2, 30)); // late reading, goes between 20 and 40

        var stats = w.GetStats(s => s.Value, percentile: 90)!.Value;
        Assert.Equal(4, stats.Count);
        Assert.Equal(25.0, stats.Median, 9);
        Assert.Equal(40.0, stats.Max);
        Assert.Equal(37.0, stats.PercentileValue, 9); // p90 of 10,20,30,40
    }

    [Fact]
    public void Stats_of_an_empty_window_are_null() =>
        Assert.Null(Make().GetStats(s => s.Value));

    [Fact]
    public void Invalid_options_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(new LateArrivalOptions { Capacity = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(new LateArrivalOptions { WindowSpan = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(new LateArrivalOptions { MaxLateness = TimeSpan.FromSeconds(-1) }));
    }

    [Fact]
    public void Many_threads_adding_keep_the_window_sorted_and_complete()
    {
        var w = Make(new LateArrivalOptions
        {
            WindowSpan = TimeSpan.FromHours(2),
            MaxLateness = TimeSpan.FromHours(1),
            Capacity = 10_000
        });

        Parallel.For(0, 1000, i => w.Add(S(i)));

        var times = Seconds(w);
        Assert.Equal(1000, times.Length);
        for (var i = 1; i < times.Length; i++)
            Assert.True(times[i - 1] <= times[i]);
    }
}