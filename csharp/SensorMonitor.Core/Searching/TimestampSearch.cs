
using SensorMonitor.Core.Buffer;

namespace SensorMonitor.Core.Searching;

public static class TimestampSearch
{
    // Searches timestamps using logical indexes.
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

    // Searches directly inside CircularBuffer without copying its data.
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

    // Recursive binary search (lower bound).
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
