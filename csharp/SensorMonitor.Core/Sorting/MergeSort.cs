namespace SensorMonitor.Core.Sorting;

/// <summary>
/// Top-down Merge Sort. Stable. O(n log n) always, O(n) extra memory.
/// </summary>
public static class MergeSort
{
    public static void Sort<T>(T[] array, IComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (array.Length < 2)
            return;

        comparer ??= Comparer<T>.Default;
        T[] buffer = new T[array.Length];
        Sort(array, buffer, 0, array.Length - 1, comparer);
    }

    private static void Sort<T>(T[] a, T[] buf, int lo, int hi, IComparer<T> cmp)
    {
        if (lo >= hi)
            return;

        int mid = lo + (hi - lo) / 2;
        Sort(a, buf, lo, mid, cmp);
        Sort(a, buf, mid + 1, hi, cmp);

        // Already in order? skip the merge.
        if (cmp.Compare(a[mid], a[mid + 1]) <= 0)
            return;

        Merge(a, buf, lo, mid, hi, cmp);
    }

    private static void Merge<T>(T[] a, T[] buf, int lo, int mid, int hi, IComparer<T> cmp)
    {
        Array.Copy(a, lo, buf, lo, hi - lo + 1);

        int i = lo, j = mid + 1, k = lo;
        while (i <= mid && j <= hi)
        {
            // "<=" takes from the left half on ties => stable.
            if (cmp.Compare(buf[i], buf[j]) <= 0)
                a[k++] = buf[i++];
            else
                a[k++] = buf[j++];
        }

        while (i <= mid)
            a[k++] = buf[i++];
        // Remaining right-half items are already in place.
    }
}