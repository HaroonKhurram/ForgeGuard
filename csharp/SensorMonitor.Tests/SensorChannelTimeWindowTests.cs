using System.Diagnostics;
using SensorMonitor.Core.Channels;

namespace SensorMonitor.Tests;

public class SensorChannelTimeWindowTests
{
    private static readonly DateTime T0 = new(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
    private static DateTime At(int seconds) => T0.AddSeconds(seconds);

    // Reading i has timestamp T0 + i seconds and value i * 10.
    private static SensorChannel Filled(int capacity, int readings)
    {
        var channel = new SensorChannel("pump1", "vibration", capacity);
        for (var i = 0; i < readings; i++)
            channel.Ingest(i * 10.0, At(i));
        return channel;
    }

    [Fact]
    public void Known_window_gives_exact_max_min_sum_average()
    {
        var result = Filled(100, 10).QueryTimeWindow(At(2), At(5)); // values 20, 30, 40, 50

        Assert.NotNull(result);
        var w = result.Value;
        Assert.Equal(4, w.SampleCount);
        Assert.Equal(50.0, w.Max);
        Assert.Equal(20.0, w.Min);
        Assert.Equal(140.0, w.Sum);
        Assert.Equal(35.0, w.Average);
    }

    [Fact]
    public void Both_ends_of_the_window_are_inclusive()
    {
        var w = Filled(100, 10).QueryTimeWindow(At(3), At(3))!.Value; // exactly one reading
        Assert.Equal(1, w.SampleCount);
        Assert.Equal(30.0, w.Sum);
    }

    [Fact]
    public void Window_larger_than_the_data_returns_everything()
    {
        var w = Filled(100, 10).QueryTimeWindow(At(-50), At(500))!.Value;
        Assert.Equal(10, w.SampleCount);
        Assert.Equal(450.0, w.Sum);
        Assert.Equal(90.0, w.Max);
        Assert.Equal(0.0, w.Min);
    }

    [Fact]
    public void Window_with_no_readings_returns_null()
    {
        var channel = Filled(100, 10);
        Assert.Null(channel.QueryTimeWindow(At(100), At(200)));   // after all
        Assert.Null(channel.QueryTimeWindow(At(-20), At(-10)));   // before all
    }

    [Fact]
    public void Window_between_two_readings_returns_null()
    {
        var channel = new SensorChannel("pump1", "vibration", 10);
        channel.Ingest(1, At(0));
        channel.Ingest(2, At(10));
        Assert.Null(channel.QueryTimeWindow(At(3), At(7)));
    }

    [Fact]
    public void Empty_channel_returns_null_and_has_no_newest_timestamp()
    {
        var channel = new SensorChannel("pump1", "vibration", 10);
        Assert.Null(channel.QueryTimeWindow(At(0), At(10)));
        Assert.Null(channel.NewestTimestamp);
    }

    [Fact]
    public void NewestTimestamp_is_the_last_reading()
    {
        Assert.Equal(At(9), Filled(100, 10).NewestTimestamp);
        Assert.Equal(At(11), Filled(5, 12).NewestTimestamp); // also after wrap-around
    }

    [Fact]
    public void To_before_from_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => Filled(10, 5).QueryTimeWindow(At(5), At(1)));
    }

    [Fact]
    public void Works_after_the_buffer_has_wrapped_around()
    {
        var channel = Filled(5, 12); // keeps readings 7..11 (values 70..110)

        var w = channel.QueryTimeWindow(At(8), At(10))!.Value; // 80, 90, 100
        Assert.Equal(3, w.SampleCount);
        Assert.Equal(100.0, w.Max);
        Assert.Equal(80.0, w.Min);
        Assert.Equal(270.0, w.Sum);

        var all = channel.QueryTimeWindow(At(0), At(100))!.Value;
        Assert.Equal(5, all.SampleCount);
        Assert.Equal(450.0, all.Sum);
        Assert.Equal(70.0, all.Min);
        Assert.Equal(110.0, all.Max);

        Assert.Null(channel.QueryTimeWindow(At(0), At(5))); // already overwritten
    }

    [Fact]
    public void Matches_a_linear_scan_on_random_windows_with_wrap_around()
    {
        var rng = new Random(2026);
        var channel = new SensorChannel("pump1", "vibration", 200);
        for (var i = 0; i < 500; i++)
            channel.Ingest(rng.NextDouble() * 100, At(i)); // wraps more than twice

        var samples = channel.GetSamplesOldestFirst();

        for (var k = 0; k < 2000; k++)
        {
            int a = rng.Next(-20, 520), b = rng.Next(-20, 520);
            var from = At(Math.Min(a, b));
            var to = At(Math.Max(a, b));

            var expected = samples.Where(s => s.Timestamp >= from && s.Timestamp <= to).ToArray();
            var actual = channel.QueryTimeWindow(from, to);

            if (expected.Length == 0)
            {
                Assert.Null(actual);
                continue;
            }

            var w = actual!.Value;
            Assert.Equal(expected.Length, w.SampleCount);
            Assert.Equal(expected.Max(s => s.Value), w.Max);
            Assert.Equal(expected.Min(s => s.Value), w.Min);
            Assert.Equal(expected.Sum(s => s.Value), w.Sum, 6);
        }
    }

    [Fact]
    public void A_query_on_an_hour_of_data_is_fast()
    {
        var channel = Filled(3600, 3600);

        var timer = Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
            channel.QueryTimeWindow(At(1000), At(3000));
        timer.Stop();

        // Very generous limit: the real figure is microseconds. UI "Run 20 queries" reports the real latency.
        Assert.True(timer.Elapsed.TotalMilliseconds / 1000 < 5);
    }
}