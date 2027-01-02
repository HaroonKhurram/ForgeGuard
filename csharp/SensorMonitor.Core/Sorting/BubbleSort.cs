namespace SensorMonitor.Core.Sorting;

/// <summary>
/// Bubble Sort. Stable, in place. O(n^2) worst/average, O(n) best (already sorted).
/// </summary>
public static class BubbleSort
{
    public static void Sort<T>(T[] array, IComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(array);
        comparer ??= Comparer<T>.Default;

        int end = array.Length - 1;
        while (end > 0)
        {
            int lastSwap = 0;
            for (int i = 0; i < end; i++)
            {
                if (comparer.Compare(array[i], array[i + 1]) > 0)
                {
                    (array[i], array[i + 1]) = (array[i + 1], array[i]);
                    lastSwap = i;
                }
            }
            // Everything after the last swap is already in final position.
            end = lastSwap;
        }
    }
}