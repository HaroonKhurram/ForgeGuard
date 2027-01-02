namespace SensorMonitor.Core.Resilience;

public sealed record QueuedInferenceWindow(
    InferenceWindowRequest Request,
    DateTimeOffset EnqueuedAt,
    int DrainAttempts = 0);

/// <summary>
/// Thread-safe bounded retry queue enforcing capacity limits, overflow eviction,
/// and Time-To-Live (TTL) expiration for delayed ML inference windows (Task N8).
/// </summary>
public sealed class BoundedInferenceQueue
{
    private readonly int _maxCapacity;
    private readonly QueueOverflowPolicy _overflowPolicy;
    private readonly TimeSpan _maxWindowAge;
    private readonly TimeProvider _timeProvider;
    private readonly LinkedList<QueuedInferenceWindow> _items = new();
    private readonly object _lock = new();

    private long _droppedCount;
    private long _expiredCount;

    public BoundedInferenceQueue(
        int maxCapacity,
        QueueOverflowPolicy overflowPolicy = QueueOverflowPolicy.DropOldest,
        TimeSpan? maxWindowAge = null,
        TimeProvider? timeProvider = null)
    {
        if (maxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCapacity), "Queue capacity must be positive.");
        }

        _maxCapacity = maxCapacity;
        _overflowPolicy = overflowPolicy;
        _maxWindowAge = maxWindowAge ?? TimeSpan.FromSeconds(30);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int Count
    {
        get { lock (_lock) { return _items.Count; } }
    }

    public long DroppedCount => Interlocked.Read(ref _droppedCount);

    public long ExpiredCount => Interlocked.Read(ref _expiredCount);

    /// <summary>
    /// Enqueues a window, applying the configured overflow policy when full.
    /// Returns true if accepted into the queue; false if rejected under RejectNewest.
    /// </summary>
    public bool Enqueue(InferenceWindowRequest request, int drainAttempts = 0)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        lock (_lock)
        {
            if (_items.Count >= _maxCapacity)
            {
                if (_overflowPolicy == QueueOverflowPolicy.RejectNewest)
                {
                    Interlocked.Increment(ref _droppedCount);
                    return false;
                }

                // DropOldest: evict the oldest window at the head and retain the newest
                _items.RemoveFirst();
                Interlocked.Increment(ref _droppedCount);
            }

            _items.AddLast(new QueuedInferenceWindow(request, now, drainAttempts));
            return true;
        }
    }

    /// <summary>
    /// Dequeues the oldest non-expired window, discarding and counting any expired entries.
    /// </summary>
    public bool TryDequeueValid(out QueuedInferenceWindow? item)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();

        lock (_lock)
        {
            while (_items.Count > 0)
            {
                QueuedInferenceWindow head = _items.First!.Value;
                _items.RemoveFirst();

                if (now - head.EnqueuedAt > _maxWindowAge)
                {
                    Interlocked.Increment(ref _expiredCount);
                    continue;
                }

                item = head;
                return true;
            }

            item = null;
            return false;
        }
    }

    /// <summary>
    /// Re-inserts a window at the front of the queue if a drain attempt failed and TTL is still valid.
    /// </summary>
    public bool TryRequeueFront(QueuedInferenceWindow item)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (now - item.EnqueuedAt > _maxWindowAge)
        {
            Interlocked.Increment(ref _expiredCount);
            return false;
        }

        lock (_lock)
        {
            if (_items.Count >= _maxCapacity)
            {
                Interlocked.Increment(ref _droppedCount);
                return false;
            }

            _items.AddFirst(item);
            return true;
        }
    }
}