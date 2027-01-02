
namespace SensorMonitor.Core.Buffer;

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

   
    public int AddAndReturnIndex(T item)
    {
        lock (_lock)
        {
            int writeIndex;
            if (_count < _items.Length)
            {
                
                writeIndex = (_head + _count) % _items.Length;
                _items[writeIndex] = item;
                _count++;
            }
            else
            {
                
                writeIndex = _head;
                _items[writeIndex] = item;
                _head = (_head + 1) % _items.Length;
            }

            return writeIndex;
        }
    }

   
    public void Add(T item) => _ = AddAndReturnIndex(item);

   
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
