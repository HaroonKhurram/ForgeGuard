namespace SensorMonitor.Core.Sorting;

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