using SensorMonitor.Core.Channels;

namespace SensorMonitor.Tests;

public class SensorChannelTests
{
    private static WindowQueryResult BruteForce(SensorSample[] samples, int l, int r)
    {
        double max = double.NegativeInfinity;
        double min = double.PositiveInfinity;
        double sum = 0;

        for (int i = l; i <= r; i++)
        {
            double v = samples[i].Value;
            if (v > max) max = v;
            if (v < min) min = v;
            sum += v;
        }

        int count = r - l + 1;
        return new WindowQueryResult(max, min, sum, sum / count, count);
    }

    [Fact]
    public void Query_EmptyChannel_ThrowsInvalidOperationException()
    {
        var channel = new SensorChannel("pump1", "vibration", capacity: 5);

        Assert.Throws<InvalidOperationException>(() => channel.QueryRange(0, 0));
        Assert.Throws<InvalidOperationException>(() => channel.QueryLast(3));
    }

    [Fact]
    public void Query_PartialBufferWithNegativeValues_IgnoresUninitializedZeroSlots()
    {
        var channel = new SensorChannel("pump1", "temp", capacity: 6);
        channel.Ingest(-15.0);
        channel.Ingest(-4.5);
        channel.Ingest(-9.0);

        var res = channel.QueryRange(0, 2);

        Assert.Equal(-4.5, res.Max, precision: 6);
        Assert.Equal(-15.0, res.Min, precision: 6);
        Assert.Equal(-28.5, res.Sum, precision: 6);
        Assert.Equal(-9.5, res.Average, precision: 6);
        Assert.Equal(3, res.SampleCount);
    }

    [Fact]
    public void QueryLast_MoreThanStoredCount_ClampsToAvailableReadings()
    {
        var channel = new SensorChannel("pump1", "vibration", capacity: 10);
        channel.Ingest(2.0);
        channel.Ingest(4.0);
        channel.Ingest(6.0);

        var res = channel.QueryLast(50);

        Assert.Equal(3, res.SampleCount);
        Assert.Equal(6.0, res.Max, precision: 6);
        Assert.Equal(2.0, res.Min, precision: 6);
        Assert.Equal(12.0, res.Sum, precision: 6);
    }

    [Fact]
    public void QueryRange_AfterWrapAround_SplitsCorrectlyAndMatchesBruteForce()
    {
        // Capacity = 5, push 7 items -> physical array holds [60, 70, 30, 40, 50], head = 2
        // Logical order: [30, 40, 50, 60, 70]
        var channel = new SensorChannel("pump1", "temp", capacity: 5);
        double[] inputs = { 10, 20, 30, 40, 50, 60, 70 };
        foreach (var v in inputs)
            channel.Ingest(v);

        // Wrapped range: logical [1..4] -> values {40, 50, 60, 70} -> physical [3..4] + [0..1]
        var wrapped = channel.QueryRange(1, 4);
        Assert.Equal(70, wrapped.Max, precision: 6);
        Assert.Equal(40, wrapped.Min, precision: 6);
        Assert.Equal(220, wrapped.Sum, precision: 6);
        Assert.Equal(55, wrapped.Average, precision: 6);
        Assert.Equal(4, wrapped.SampleCount);

        // Non-wrapped range inside wrapped buffer: logical [0..2] -> {30, 40, 50} -> physical [2..4]
        var contiguousRight = channel.QueryRange(0, 2);
        Assert.Equal(50, contiguousRight.Max, precision: 6);
        Assert.Equal(30, contiguousRight.Min, precision: 6);
        Assert.Equal(120, contiguousRight.Sum, precision: 6);

        // Non-wrapped range at start of physical array: logical [3..4] -> {60, 70} -> physical [0..1]
        var contiguousLeft = channel.QueryRange(3, 4);
        Assert.Equal(70, contiguousLeft.Max, precision: 6);
        Assert.Equal(60, contiguousLeft.Min, precision: 6);
        Assert.Equal(130, contiguousLeft.Sum, precision: 6);

        // Exact seam boundary: logical [2..3] -> {50, 60} -> physical [4..4] + [0..0]
        var seam = channel.QueryRange(2, 3);
        Assert.Equal(60, seam.Max, precision: 6);
        Assert.Equal(50, seam.Min, precision: 6);
        Assert.Equal(110, seam.Sum, precision: 6);
    }

    [Fact]
    public void CapacityOne_OverwriteAlwaysUpdatesSingleSlot()
    {
        var channel = new SensorChannel("pump2", "vibration", capacity: 1);
        channel.Ingest(5.0);
        Assert.Equal(5.0, channel.QueryLast(1).Max, precision: 6);

        channel.Ingest(99.5);
        var res = channel.QueryRange(0, 0);
        Assert.Equal(99.5, res.Max, precision: 6);
        Assert.Equal(99.5, res.Min, precision: 6);
        Assert.Equal(99.5, res.Sum, precision: 6);
    }

    [Fact]
    public void InvalidArguments_ThrowExpectedExceptions()
    {
        var channel = new SensorChannel("pump1", "temp", capacity: 4);
        channel.Ingest(10);
        channel.Ingest(20);

        Assert.Throws<ArgumentOutOfRangeException>(() => channel.QueryRange(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => channel.QueryRange(0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => channel.QueryRange(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => channel.QueryLast(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => channel.Ingest(double.NaN));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(13)]
    public void StressTest_EverySubrangeMatchesBruteForceAcrossMultipleWraps(int capacity)
    {
        var rng = new Random(42 + capacity);
        var channel = new SensorChannel("pump3", "vibration", capacity);

        int totalWrites = capacity * 5 + 3;
        for (int step = 0; step < totalWrites; step++)
        {
            double value = Math.Round((rng.NextDouble() * 200.0) - 50.0, 3);
            channel.Ingest(value, DateTime.UtcNow.AddSeconds(step));

            var snapshot = channel.GetSamplesOldestFirst();
            int n = snapshot.Length;

            for (int l = 0; l < n; l++)
            {
                for (int r = l; r < n; r++)
                {
                    var expected = BruteForce(snapshot, l, r);
                    var actual = channel.QueryRange(l, r);

                    Assert.Equal(expected.Max, actual.Max, precision: 6);
                    Assert.Equal(expected.Min, actual.Min, precision: 6);
                    Assert.Equal(expected.Sum, actual.Sum, precision: 6);
                    Assert.Equal(expected.Average, actual.Average, precision: 6);
                    Assert.Equal(expected.SampleCount, actual.SampleCount);
                }
            }
        }
    }
}