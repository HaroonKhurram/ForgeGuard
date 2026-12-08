
namespace SensorMonitor.Core.Buffer;

/// <summary>
/// A fixed-size circular queue built on a plain array.
/// When full, adding a new item overwrites the oldest one.
/// </summary>
public class CircularBuffer<T>
{
    private readonly T[] _items;
    private int _head;
    private int _count;
    private readonly object _lock = new();

    public CircularBuffer(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(capacity),
                "Capacity must be greater than 0.");

        _items = new T[capacity];
    }

    public int Capacity => _items.Length;

    /// <summary>
    /// Adds an item. If the buffer is full, the oldest item is overwritten.
    /// </summary>
    public void Add(T item)
    {
        lock (_lock)
        {
            if (_count < _items.Length)
            {
                _items[(_head + _count) % _items.Length] = item;
                _count++;
            }
            else
            {
                _items[_head] = item;
                _head = (_head + 1) % _items.Length;
            }
        }
    }

    /// <summary>
    /// How many items are stored right now (0 up to Capacity).
    /// </summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _count;
            }
        }
    }

    /// <summary>
    /// Returns a copy of the stored items, oldest first, newest last.
    /// </summary>
    public T[] ToArrayOldestFirst()
    {
        lock (_lock)
        {
            var result = new T[_count];

            for (int i = 0; i < _count; i++)
            {
                result[i] = _items[(_head + i) % _items.Length];
            }

            return result;
        }
    }

    /// <summary>
    /// Reads the buffer while keeping the lock for the entire operation.
    /// Items are accessed using logical indexes (oldest first).
    /// </summary>
    public TResult WithReadLock<TResult>(
        Func<int, Func<int, T>, TResult> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        lock (_lock)
        {
            T GetAt(int logicalIndex)
            {
                if ((uint)logicalIndex >= (uint)_count)
                    throw new ArgumentOutOfRangeException(nameof(logicalIndex));

                return _items[(_head + logicalIndex) % _items.Length];
            }

            return action(_count, GetAt);
        }
    }
}
