
namespace SensorMonitor.Core.Buffer;

/// <summary>
/// A fixed-size circular queue built on a plain array.
/// When full, adding a new item overwrites the oldest one.
/// </summary>
public class CircularBuffer<T>
{
    private readonly T[] _items;   // the fixed array that holds the data
    private int _head;             // array index of the OLDEST item
    private int _count;            // how many items are stored right now
    private readonly object _lock = new();  // protects against MQTT writing while the dashboard reads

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
    /// Physical array index of the oldest item currently in the buffer.
    /// </summary>
    public int Head
    {
        get
        {
            lock (_lock)
            {
                return _head;
            }
        }
    }

    /// <summary>
    /// Adds an item and returns the physical array slot index where it was written.
    /// If the buffer is full, the oldest item is overwritten.
    /// </summary>
    public int AddAndReturnIndex(T item)
    {
        lock (_lock)
        {
            int writeIndex;
            if (_count < _items.Length)
            {
                // Not full: write in the next free seat.
                writeIndex = (_head + _count) % _items.Length;
                _items[writeIndex] = item;
                _count++;
            }
            else
            {
                // Full: overwrite the oldest item, then move the head forward.
                writeIndex = _head;
                _items[writeIndex] = item;
                _head = (_head + 1) % _items.Length;
            }

            return writeIndex;
        }
    }

    /// <summary>
    /// Adds an item. If the buffer is full, the oldest item is overwritten.
    /// </summary>
    public void Add(T item) => _ = AddAndReturnIndex(item);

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
