
using SensorMonitor.Core.Buffer;
using SensorMonitor.Core.Searching;

namespace SensorMonitor.Tests;

public class TimestampSearchTests
{
    private static readonly DateTime Start =
        new(2026, 12, 8, 10, 0, 0);

    private static readonly DateTime[] Times =
    {
        Start,
        Start.AddMinutes(10),
        Start.AddMinutes(20),
        Start.AddMinutes(30),
        Start.AddMinutes(40)
    };

    [Fact]
    public void FindsFirstTimestamp_EqualToCutoff()
    {
        int result = TimestampSearch.FindStartIndex(
            Times.Length, i => Times[i], Start.AddMinutes(20));

        Assert.Equal(2, result);
    }

    [Fact]
    public void FindsFirstTimestamp_GreaterThanCutoff()
    {
        int result = TimestampSearch.FindStartIndex(
            Times.Length, i => Times[i], Start.AddMinutes(15));

        Assert.Equal(2, result);
    }

    [Fact]
    public void ReturnsCount_WhenAllTimestampsAreOlder()
    {
        int result = TimestampSearch.FindStartIndex(
            Times.Length, i => Times[i], Start.AddHours(1));

        Assert.Equal(5, result);
    }

    [Fact]
    public void ReturnsZero_WhenAllTimestampsAreNewer()
    {
        int result = TimestampSearch.FindStartIndex(
            Times.Length, i => Times[i], Start.AddMinutes(-10));

        Assert.Equal(0, result);
    }

    [Fact]
    public void ReturnsZero_WhenBufferIsEmpty()
    {
        int result = TimestampSearch.FindStartIndex(
            0, _ => throw new Exception("Should not be called"), Start);

        Assert.Equal(0, result);
    }

    [Fact]
    public void FindsStartIndex_InCircularBuffer()
    {
        var buffer = new CircularBuffer<DateTime>(3);

        buffer.Add(Start);
        buffer.Add(Start.AddMinutes(10));
        buffer.Add(Start.AddMinutes(20));

        int result = TimestampSearch.FindStartIndex(
            buffer,
            time => time,
            Start.AddMinutes(10));

        Assert.Equal(1, result);
    }

    [Fact]
    public void FindsStartIndex_AfterBufferWrapsAround()
    {
        var buffer = new CircularBuffer<DateTime>(3);

        buffer.Add(Start);
        buffer.Add(Start.AddMinutes(10));
        buffer.Add(Start.AddMinutes(20));
        buffer.Add(Start.AddMinutes(30));

        int result = TimestampSearch.FindStartIndex(
            buffer,
            time => time,
            Start.AddMinutes(15));

        Assert.Equal(1, result);
    }

    [Fact]
    public void ReturnsCount_WhenCutoffIsAfterAllBufferItems()
    {
        var buffer = new CircularBuffer<DateTime>(3);

        buffer.Add(Start);
        buffer.Add(Start.AddMinutes(10));

        int result = TimestampSearch.FindStartIndex(
            buffer,
            time => time,
            Start.AddHours(1));

        Assert.Equal(2, result);
    }
}
