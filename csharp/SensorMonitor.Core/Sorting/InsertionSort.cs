namespace SensorMonitor.Core.Sorting;

/// <summary>
/// Insertion Sort. Stable, in place. O(n^2) worst/average, O(n) best.
/// Also used by D6 to place a late-arriving reading into an already sorted window.
/// </summary>
public static class InsertionSort
{
    public static void Sort<T>(T[] array, IComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(array);
        comparer ??= Comparer<T>.Default;

        for (int i = 1; i < array.Length; i++)
        {
            T key = array[i];
            int j = i - 1;

            // ">" (not ">=") keeps equal elements in original order => stable.
            while (j >= 0 && comparer.Compare(array[j], key) > 0)
            {
                array[j + 1] = array[j];
                j--;
            }
            array[j + 1] = key;
        }
    }

    /// <summary>
    /// Inserts <paramref name="item"/> into the sorted list <paramref name="sorted"/>,
    /// after any equal elements (stable). O(n) shift.
    /// </summary>
    public static void InsertSorted<T>(List<T> sorted, T item, IComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        comparer ??= Comparer<T>.Default;

        int i = sorted.Count;
        while (i > 0 && comparer.Compare(sorted[i - 1], item) > 0)
            i--;

        sorted.Insert(i, item);
    }
}