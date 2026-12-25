using SensorMonitor.Core.Searching;
using SensorMonitor.Core.Buffer;
using SensorMonitor.Core.SegmentTrees;

namespace SensorMonitor.Core.Channels;

/// <summary>
/// A single timestamped numeric reading stored in a SensorChannel.
/// </summary>
public readonly record struct SensorSample(DateTime Timestamp, double Value);

/// <summary>
/// Result of a range aggregate query over a SensorChannel window.
/// </summary>
public readonly record struct WindowQueryResult(
    double Max,
    double Min,
    double Sum,
    double Average,
    int SampleCount);

/// <summary>
/// Owns one CircularBuffer and one SegmentTree for a single sensor (e.g., pump1 vibration).
/// Keeps leaf indices mirrored 1-to-1 with physical buffer slots and handles circular wrap-around.
/// Thread-safe: all ingest and query operations share a single lock.
/// </summary>
public class SensorChannel
{
    private readonly CircularBuffer<SensorSample> _buffer;
    private readonly SegmentTree _tree;
    private readonly object _lock = new();

    public string MachineId { get; }
    public string SensorId { get; }
    public int Capacity => _buffer.Capacity;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _buffer.Count;
            }
        }
    }

    public SensorChannel(string machineId, string sensorId, int capacity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sensorId);

        MachineId = machineId;
        SensorId = sensorId;

        _buffer = new CircularBuffer<SensorSample>(capacity);
        _tree = new SegmentTree();
        _tree.Build(new double[capacity]);
    }

    /// <summary>
    /// Stores a new reading in the CircularBuffer and updates the matching SegmentTree leaf atomically.
    /// </summary>
    public void Ingest(double value, DateTime timestamp)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            throw new ArgumentOutOfRangeException(nameof(value), "Reading must be a finite number.");

        lock (_lock)
        {
            int writeIndex = _buffer.AddAndReturnIndex(new SensorSample(timestamp, value));
            _tree.Update(writeIndex, value);
        }
    }

    /// <summary>
    /// Convenience overload using UTC now as the timestamp.
    /// </summary>
    public void Ingest(double value) => Ingest(value, DateTime.UtcNow);

    /// <summary>
    /// Queries max, min, sum and average over the inclusive logical range [logicalStart, logicalEnd],
    /// where 0 is the oldest reading currently stored and (Count - 1) is the newest.
    /// Splits automatically into two SegmentTree queries when the range wraps past the end of the array.
    /// </summary>
    public WindowQueryResult QueryRange(int logicalStart, int logicalEnd)
    {
        lock (_lock)
        {
            int count = _buffer.Count;
            if (count == 0)
                throw new InvalidOperationException("Cannot query an empty sensor channel.");

            if (logicalStart < 0 || logicalEnd >= count || logicalStart > logicalEnd)
                throw new ArgumentOutOfRangeException(
                    nameof(logicalStart),
                    $"Logical range [{logicalStart}..{logicalEnd}] is invalid for {count} stored readings.");

            int capacity = _buffer.Capacity;
            int head = _buffer.Head;

            int physStart = (head + logicalStart) % capacity;
            int physEnd = (head + logicalEnd) % capacity;
            int sampleCount = logicalEnd - logicalStart + 1;

            double max;
            double min;
            double sum;

            if (physStart <= physEnd)
            {
                // Contiguous inside the underlying array: single O(log n) query.
                max = _tree.QueryMax(physStart, physEnd);
                min = _tree.QueryMin(physStart, physEnd);
                sum = _tree.QuerySum(physStart, physEnd);
            }
            else
            {
                // Wrapped past the array boundary: split into [physStart..capacity-1] and [0..physEnd].
                max = Math.Max(
                    _tree.QueryMax(physStart, capacity - 1),
                    _tree.QueryMax(0, physEnd));

                min = Math.Min(
                    _tree.QueryMin(physStart, capacity - 1),
                    _tree.QueryMin(0, physEnd));

                sum = _tree.QuerySum(physStart, capacity - 1)
                    + _tree.QuerySum(0, physEnd);
            }

            return new WindowQueryResult(max, min, sum, sum / sampleCount, sampleCount);
        }
    }

    /// <summary>
    /// Queries the most recent 'sampleCount' readings.
    /// If fewer than 'sampleCount' readings exist, queries all available readings.
    /// </summary>
    public WindowQueryResult QueryLast(int sampleCount)
    {
        if (sampleCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleCount), "Sample count must be greater than 0.");

        lock (_lock)
        {
            int count = _buffer.Count;
            if (count == 0)
                throw new InvalidOperationException("Cannot query an empty sensor channel.");

            int actualCount = Math.Min(sampleCount, count);
            int logicalStart = count - actualCount;
            int logicalEnd = count - 1;

            return QueryRange(logicalStart, logicalEnd);
        }
    }

    /// <summary>
    /// Returns a snapshot of all currently stored samples in chronological order (oldest first).
    /// Useful for ML window extraction and brute-force test verification.
    /// </summary>
    public SensorSample[] GetSamplesOldestFirst()
    {
        lock (_lock)
        {
            return _buffer.ToArrayOldestFirst();
        }
    }
        /// <summary>Timestamp of the newest stored reading, or null if the channel is empty.</summary>
    public DateTime? NewestTimestamp
    {
        get
        {
            lock (_lock)
            {
                return _buffer.WithReadLock<DateTime?>((count, getAt) =>
                    count == 0 ? null : getAt(count - 1).Timestamp);
            }
        }
    }

    /// <summary>
    /// D9: Max/Min/Sum/Average of readings whose timestamp is in [from, to] (inclusive).
    /// Two O(log n) binary searches (D4) give the logical index range, then one
    /// Segment Tree range query (D3b) answers it. Returns null if no reading is inside.
    /// </summary>
    public WindowQueryResult? QueryTimeWindow(DateTime from, DateTime to)
    {
        if (to < from)
            throw new ArgumentException("'to' must not be earlier than 'from'.", nameof(to));

        lock (_lock)
        {
            if (_buffer.Count == 0)
                return null;

            int start = TimestampSearch.FindStartIndex(_buffer, s => s.Timestamp, from);
            int endExclusive = to == DateTime.MaxValue
                ? _buffer.Count
                : TimestampSearch.FindStartIndex(_buffer, s => s.Timestamp, to.AddTicks(1));
            int end = endExclusive - 1;

            if (start > end)
                return null;

            return QueryRange(start, end);
        }
    }
}