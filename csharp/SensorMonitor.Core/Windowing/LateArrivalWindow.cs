using SensorMonitor.Core.Sorting;

namespace SensorMonitor.Core.Windowing;

public sealed class LateArrivalOptions
{
    /// <summary>Readings older than (newest - WindowSpan) leave the window.</summary>
    public TimeSpan WindowSpan { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A reading older than the newest one is still accepted (and moved into its
    /// sorted place) if it is at most this late. Anything later is dropped.
    /// </summary>
    public TimeSpan MaxLateness { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Hard limit on stored readings; the oldest are removed first.</summary>
    public int Capacity { get; init; } = 10_000;
}

public enum AddOutcome
{
    Appended,        // newest so far, went to the end
    Reordered,       // arrived late, inserted into its sorted position
    DroppedTooLate   // later than MaxLateness (or older than the window), ignored
}

/// <summary>
/// D6: keeps readings sorted by timestamp even when some arrive late.
/// A late reading is placed with insertion sort (InsertionSort.InsertSorted).
/// Thread-safe.
/// </summary>
public sealed class LateArrivalWindow<T>
{
    private readonly LateArrivalOptions _options;
    private readonly Func<T, DateTime> _timeOf;
    private readonly IComparer<T> _byTime;
    private readonly List<T> _items = new();
    private readonly object _lock = new();
    private long _reordered;
    private long _dropped;

    public LateArrivalWindow(Func<T, DateTime> timeSelector, LateArrivalOptions? options = null)
    {
        _timeOf = timeSelector ?? throw new ArgumentNullException(nameof(timeSelector));
        _options = options ?? new LateArrivalOptions();

        if (_options.WindowSpan <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "WindowSpan must be greater than 0.");
        if (_options.MaxLateness < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxLateness cannot be negative.");
        if (_options.Capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Capacity must be greater than 0.");

        _byTime = Comparer<T>.Create((a, b) => _timeOf(a).CompareTo(_timeOf(b)));
    }

    public int Count
    {
        get { lock (_lock) return _items.Count; }
    }

    /// <summary>How many late readings were moved into their sorted place.</summary>
    public long ReorderedCount
    {
        get { lock (_lock) return _reordered; }
    }

    /// <summary>How many readings were dropped for being too late.</summary>
    public long DroppedCount
    {
        get { lock (_lock) return _dropped; }
    }

    public AddOutcome Add(T item)
    {
        var time = _timeOf(item);

        lock (_lock)
        {
            // Normal case: the newest reading goes to the end. O(1).
            // (Equal timestamps also go after existing ones, so arrival order is kept.)
            if (_items.Count == 0 || time >= _timeOf(_items[^1]))
            {
                _items.Add(item);
                Trim();
                return AddOutcome.Appended;
            }

            // Late reading.
            var lateness = _timeOf(_items[^1]) - time;
            var limit = _options.MaxLateness < _options.WindowSpan
                ? _options.MaxLateness
                : _options.WindowSpan;

            if (lateness > limit)
            {
                _dropped++;
                return AddOutcome.DroppedTooLate;
            }

            InsertionSort.InsertSorted(_items, item, _byTime); // O(n) shift, stable
            _reordered++;
            Trim();
            return AddOutcome.Reordered;
        }
    }

    /// <summary>Copy of the window, oldest first.</summary>
    public T[] Snapshot()
    {
        lock (_lock) return _items.ToArray();
    }

    /// <summary>
    /// Median, percentile and basic stats of the current window, or null if it is empty.
    /// The sorting happens outside the lock so writers are not blocked.
    /// </summary>
    public WindowStats? GetStats(Func<T, double> valueSelector, double percentile = 95,
                                 SortAlgorithm algorithm = SortAlgorithm.Merge)
    {
        ArgumentNullException.ThrowIfNull(valueSelector);

        double[] values;
        lock (_lock)
        {
            values = new double[_items.Count];
            for (int i = 0; i < values.Length; i++)
                values[i] = valueSelector(_items[i]);
        }

        return values.Length == 0
            ? null
            : WindowStatistics.Compute(values, percentile, algorithm);
    }

    // Caller must hold _lock and the list must not be empty.
    private void Trim()
    {
        var newest = _timeOf(_items[^1]);

        int remove = 0;
        while (remove < _items.Count && newest - _timeOf(_items[remove]) > _options.WindowSpan)
            remove++;

        if (_items.Count - remove > _options.Capacity)
            remove = _items.Count - _options.Capacity;

        if (remove > 0)
            _items.RemoveRange(0, remove);
    }
}