namespace SensorMonitor.Core.Sorting;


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

            while (j >= 0 && comparer.Compare(array[j], key) > 0)
            {
                array[j + 1] = array[j];
                j--;
            }
            array[j + 1] = key;
        }
    }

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