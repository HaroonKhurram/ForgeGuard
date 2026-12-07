using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace SensorMonitor.Ingest.Queues;

/// <summary>
/// D2: thread-safe FIFO queue (singly linked list) between the MQTT receiver
/// and the processor. Bounded, supports blocking dequeue and graceful shutdown.
/// </summary>
public sealed class ThreadSafeQueue<T>
{
    private sealed class Node
    {
        public T Value;
        public Node? Next;
        public Node(T value) => Value = value;
    }

    private readonly object _lock = new();
    private readonly int _capacity;
    private readonly OverflowPolicy _policy;

    private Node? _head;
    private Node? _tail;
    private int _count;
    private long _dropped;
    private bool _completed;

    public ThreadSafeQueue(int capacity = 10_000, OverflowPolicy policy = OverflowPolicy.DropOldest)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _policy = policy;
    }

    public int Count
    {
        get { lock (_lock) return _count; }
    }

    /// <summary>How many items were lost because the queue was full.</summary>
    public long DroppedCount
    {
        get { lock (_lock) return _dropped; }
    }

    /// <summary>True when Complete() was called AND every item has been taken out.</summary>
    public bool IsCompleted
    {
        get { lock (_lock) return _completed && _count == 0; }
    }

    /// <summary>
    /// Adds an item. Returns false if the queue is completed, or if it is full
    /// and the policy is Reject.
    /// </summary>
    public bool TryEnqueue(T item)
    {
        lock (_lock)
        {
            if (_completed) return false;

            if (_count >= _capacity)
            {
                if (_policy == OverflowPolicy.Reject)
                {
                    _dropped++;
                    return false;
                }

                // DropOldest: remove the head to make room.
                _head = _head!.Next;
                if (_head == null) _tail = null;
                _count--;
                _dropped++;
            }

            var node = new Node(item);
            if (_tail == null)
            {
                _head = _tail = node;
            }
            else
            {
                _tail.Next = node;
                _tail = node;
            }
            _count++;

            Monitor.Pulse(_lock); // wake one waiting consumer
            return true;
        }
    }

    /// <summary>Non-blocking: returns false immediately if the queue is empty.</summary>
    public bool TryDequeue([MaybeNullWhen(false)] out T item)
    {
        lock (_lock) return DequeueLocked(out item);
    }

    /// <summary>
    /// Blocking: waits up to 'timeout' for an item. Returns false on timeout, or
    /// when the queue is completed and empty. Use a finite timeout (for example
    /// 200 ms) inside a loop that checks IsCompleted.
    /// </summary>
    public bool TryDequeue(TimeSpan timeout, [MaybeNullWhen(false)] out T item)
    {
        if (timeout < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));

        var clock = Stopwatch.StartNew();
        lock (_lock)
        {
            while (_head == null)
            {
                if (_completed)
                {
                    item = default;
                    return false;
                }

                var remaining = timeout - clock.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    item = default;
                    return false;
                }

                Monitor.Wait(_lock, remaining);
            }

            return DequeueLocked(out item);
        }
    }

    /// <summary>
    /// No more items will be accepted. Consumers drain what is left, then
    /// TryDequeue returns false and IsCompleted becomes true.
    /// </summary>
    public void Complete()
    {
        lock (_lock)
        {
            _completed = true;
            Monitor.PulseAll(_lock); // wake every blocked consumer
        }
    }

    // Caller must hold _lock.
    private bool DequeueLocked([MaybeNullWhen(false)] out T item)
    {
        if (_head == null)
        {
            item = default;
            return false;
        }

        item = _head.Value;
        _head = _head.Next;
        if (_head == null) _tail = null;
        _count--;
        return true;
    }
}