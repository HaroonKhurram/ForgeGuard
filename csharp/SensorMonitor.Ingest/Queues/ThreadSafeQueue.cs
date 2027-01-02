using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace SensorMonitor.Ingest.Queues;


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

    
    public long DroppedCount
    {
        get { lock (_lock) return _dropped; }
    }

    
    public bool IsCompleted
    {
        get { lock (_lock) return _completed && _count == 0; }
    }

    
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

            Monitor.Pulse(_lock); 
            return true;
        }
    }

    
    public bool TryDequeue([MaybeNullWhen(false)] out T item)
    {
        lock (_lock) return DequeueLocked(out item);
    }

  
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

    
    public void Complete()
    {
        lock (_lock)
        {
            _completed = true;
            Monitor.PulseAll(_lock); 
        }
    }

    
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