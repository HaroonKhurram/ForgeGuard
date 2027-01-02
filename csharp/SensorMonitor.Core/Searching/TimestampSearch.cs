using SensorMonitor.Core.Buffer;

namespace SensorMonitor.Core.Searching;

public static class TimestampSearch
{
    public static int FindStartIndex(
        int count,
        Func<int, DateTime> timeAt,
        DateTime cutoff)
    {
        ArgumentNullException.ThrowIfNull(timeAt);

        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));

        return Search(timeAt, cutoff, 0, count);
    }

    public static int FindStartIndex<T>(
        CircularBuffer<T> buffer,
        Func<T, DateTime> timestampSelector,
        DateTime cutoff)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(timestampSelector);

        return buffer.WithReadLock((count, getAt) =>
            FindStartIndex(
                count,
                i => timestampSelector(getAt(i)),
                cutoff));
    }

    private static int Search(
        Func<int, DateTime> timeAt,
        DateTime cutoff,
        int low,
        int high)
    {
        if (low >= high)
            return low;

        int mid = low + (high - low) / 2;

        if (timeAt(mid) < cutoff)
            return Search(timeAt, cutoff, mid + 1, high);

        return Search(timeAt, cutoff, low, mid);
    }
}