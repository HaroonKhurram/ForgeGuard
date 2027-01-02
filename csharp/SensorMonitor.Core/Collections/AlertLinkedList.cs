using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace SensorMonitor.Core.Collections;

/// <summary>
/// D7: our own doubly linked list (not System.Collections.Generic.LinkedList).
/// Newest item is at the head. AddFirst and TryRemoveLast are O(1).
/// Not thread-safe by itself; AlertHistory adds the lock.
/// </summary>
public sealed class AlertLinkedList<T> : IEnumerable<T>
{
    private sealed class Node
    {
        public T Value;
        public Node? Previous;
        public Node? Next;
        public Node(T value) => Value = value;
    }

    private Node? _head;
    private Node? _tail;

    public int Count { get; private set; }

    /// <summary>Inserts at the head (newest first). O(1).</summary>
    public void AddFirst(T value)
    {
        var node = new Node(value);
        if (_head == null)
        {
            _head = _tail = node;
        }
        else
        {
            node.Next = _head;
            _head.Previous = node;
            _head = node;
        }
        Count++;
    }

    /// <summary>Removes the oldest item (the tail). O(1) because the list is doubly linked.</summary>
    public bool TryRemoveLast([MaybeNullWhen(false)] out T value)
    {
        if (_tail == null)
        {
            value = default;
            return false;
        }

        value = _tail.Value;
        _tail = _tail.Previous;
        if (_tail == null) _head = null;
        else _tail.Next = null;
        Count--;
        return true;
    }

    public void Clear()
    {
        _head = _tail = null;
        Count = 0;
    }

    /// <summary>Walks from newest to oldest. O(n).</summary>
    public IEnumerator<T> GetEnumerator()
    {
        for (var node = _head; node != null; node = node.Next)
            yield return node.Value;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}