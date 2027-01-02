using SensorMonitor.Core.Searching;
using SensorMonitor.Core.Buffer;
using SensorMonitor.Core.SegmentTrees;

namespace SensorMonitor.Core.Channels;


public readonly record struct SensorSample(DateTime Timestamp, double Value);


public readonly record struct WindowQueryResult(
    double Max,
    double Min,
    double Sum,
    double Average,
    int SampleCount);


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

    public void Ingest(double value) => Ingest(value, DateTime.UtcNow);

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
                max = _tree.QueryMax(physStart, physEnd);
                min = _tree.QueryMin(physStart, physEnd);
                sum = _tree.QuerySum(physStart, physEnd);
            }
            else
            {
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

    public SensorSample[] GetSamplesOldestFirst()
    {
        lock (_lock)
        {
            return _buffer.ToArrayOldestFirst();
        }
    }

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