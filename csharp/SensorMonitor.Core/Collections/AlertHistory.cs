namespace SensorMonitor.Core.Collections;

/// <summary>
/// D7: bounded, thread-safe alert history stored in our own linked list.
/// Insertion is O(1); filtering by machine and severity is O(n) (newest first).
/// Generic on purpose: works with D10's AlertEvent, e.g.
///   new AlertHistory&lt;AlertEvent&gt;(a => a.MachineId, a => (int)a.Severity)
/// </summary>
public sealed class AlertHistory<TAlert> where TAlert : class
{
    private readonly AlertLinkedList<TAlert> _list = new();
    private readonly Func<TAlert, string> _machineOf;
    private readonly Func<TAlert, int> _severityOf;
    private readonly int _capacity;
    private readonly object _lock = new();
    private long _evicted;

    public AlertHistory(Func<TAlert, string> machineSelector,
                        Func<TAlert, int> severitySelector,
                        int capacity = 1000)
    {
        _machineOf = machineSelector ?? throw new ArgumentNullException(nameof(machineSelector));
        _severityOf = severitySelector ?? throw new ArgumentNullException(nameof(severitySelector));
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    public int Count
    {
        get { lock (_lock) return _list.Count; }
    }

    /// <summary>How many old alerts were removed because the history was full.</summary>
    public long EvictedCount
    {
        get { lock (_lock) return _evicted; }
    }

    /// <summary>Adds an alert as the newest entry. O(1). Oldest entry is dropped when full.</summary>
    public void Add(TAlert alert)
    {
        ArgumentNullException.ThrowIfNull(alert);

        lock (_lock)
        {
            _list.AddFirst(alert);
            if (_list.Count > _capacity)
            {
                _list.TryRemoveLast(out _);
                _evicted++;
            }
        }
    }

    /// <summary>
    /// Newest-first list of alerts matching every filter that is given.
    /// machineId is compared ignoring case. Severity filters are inclusive.
    /// </summary>
    public IReadOnlyList<TAlert> Query(string? machineId = null,
                                       int? minSeverity = null,
                                       int? maxSeverity = null,
                                       int? maxResults = null)
    {
        if (minSeverity is { } lo && maxSeverity is { } hi && lo > hi)
            throw new ArgumentException("minSeverity must not be greater than maxSeverity.");
        if (maxResults is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxResults));

        var result = new List<TAlert>();
        lock (_lock)
        {
            foreach (var alert in _list)
            {
                if (machineId != null &&
                    !string.Equals(_machineOf(alert), machineId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var severity = _severityOf(alert);
                if (minSeverity is { } min && severity < min) continue;
                if (maxSeverity is { } max && severity > max) continue;

                result.Add(alert);
                if (maxResults is { } limit && result.Count >= limit) break; // newest first: stop early
            }
        }
        return result;
    }

    public IReadOnlyList<TAlert> ByMachine(string machineId) => Query(machineId: machineId);

    public IReadOnlyList<TAlert> BySeverity(int severity) =>
        Query(minSeverity: severity, maxSeverity: severity);

    public IReadOnlyList<TAlert> Latest(int count) => Query(maxResults: count);

    public void Clear()
    {
        lock (_lock) _list.Clear();
    }
}