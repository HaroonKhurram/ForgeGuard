using System.Collections.Concurrent;

namespace SensorMonitor.Ingest.Validation;

public sealed class RejectionCounter
{
    private readonly ConcurrentDictionary<ValidationError, long> _counts = new();

    public void Record(ValidationError error)
    {
        _counts.AddOrUpdate(error, 1, (_, count) => count + 1);
    }

    public long GetCount(ValidationError error)
    {
        return _counts.TryGetValue(error, out var count) ? count : 0;
    }

    public IReadOnlyDictionary<ValidationError, long> GetAllCounts()
    {
        return new Dictionary<ValidationError, long>(_counts);
    }
}