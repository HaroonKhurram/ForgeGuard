namespace SensorMonitor.Core.Sorting;

/// <summary>
/// Quick Sort (Hoare partition, middle pivot). NOT stable, in place.
/// O(n log n) average, O(n^2) worst. Recursion always goes into the smaller
/// partition and loops on the larger, so stack depth is O(log n).
/// </summary>
public static class QuickSort
{
    public static void Sort<T>(T[] array, IComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (array.Length < 2)
            return;

        comparer ??= Comparer<T>.Default;
        Sort(array, 0, array.Length - 1, comparer);
    }

    private static void Sort<T>(T[] a, int lo, int hi, IComparer<T> cmp)
    {
        while (lo < hi)
        {
            T pivot = a[lo + (hi - lo) / 2];
            int i = lo, j = hi;

            while (i <= j)
            {
                while (cmp.Compare(a[i], pivot) < 0) i++;
                while (cmp.Compare(a[j], pivot) > 0) j--;

                if (i <= j)
                {
                    (a[i], a[j]) = (a[j], a[i]);
                    i++;
                    j--;
                }
            }

            // Now [lo..j] <= pivot <= [i..hi]. Recurse smaller, loop larger.
            if (j - lo < hi - i)
            {
                Sort(a, lo, j, cmp);
                lo = i;
            }
            else
            {
                Sort(a, i, hi, cmp);
                hi = j;
            }
        }
    }
}