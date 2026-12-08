namespace SensorMonitor.Core.Sorting;

/// <summary>
/// Selection Sort. NOT stable, in place. O(n^2) always, at most n-1 swaps.
/// </summary>
public static class SelectionSort
{
    public static void Sort<T>(T[] array, IComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(array);
        comparer ??= Comparer<T>.Default;

        for (int i = 0; i < array.Length - 1; i++)
        {
            int min = i;
            for (int j = i + 1; j < array.Length; j++)
            {
                if (comparer.Compare(array[j], array[min]) < 0)
                    min = j;
            }

            if (min != i)
                (array[i], array[min]) = (array[min], array[i]);
        }
    }
}