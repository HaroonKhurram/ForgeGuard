namespace SensorMonitor.Core.Sorting;

public enum SortAlgorithm
{
    Bubble,
    Selection,
    Insertion,
    Merge,
    Quick
}

/// <summary>
/// Picks one of the five from-scratch sorts by name (used by D6 and the D8 benchmark).
/// </summary>
public static class Sorter
{
    public static void Sort<T>(SortAlgorithm algorithm, T[] array, IComparer<T>? comparer = null)
    {
        switch (algorithm)
        {
            case SortAlgorithm.Bubble: BubbleSort.Sort(array, comparer); break;
            case SortAlgorithm.Selection: SelectionSort.Sort(array, comparer); break;
            case SortAlgorithm.Insertion: InsertionSort.Sort(array, comparer); break;
            case SortAlgorithm.Merge: MergeSort.Sort(array, comparer); break;
            case SortAlgorithm.Quick: QuickSort.Sort(array, comparer); break;
            default: throw new ArgumentOutOfRangeException(nameof(algorithm));
        }
    }

    public static bool IsStable(SortAlgorithm algorithm) =>
        algorithm is SortAlgorithm.Bubble or SortAlgorithm.Insertion or SortAlgorithm.Merge;
}