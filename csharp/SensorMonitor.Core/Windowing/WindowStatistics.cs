using SensorMonitor.Core.Sorting;

namespace SensorMonitor.Core.Windowing;

public readonly record struct WindowStats(
    int Count,
    double Min,
    double Max,
    double Mean,
    double Median,
    double PercentileRank,
    double PercentileValue);

/// <summary>
/// D6: window statistics. Sorting uses our own D5 algorithms (never Array.Sort).
/// Percentile = linear interpolation between closest ranks (same as NumPy's default).
/// </summary>
public static class WindowStatistics
{
    public static double Median(IEnumerable<double> values,
                                SortAlgorithm algorithm = SortAlgorithm.Merge) =>
        Percentile(values, 50, algorithm);

    public static double Percentile(IEnumerable<double> values, double percentile,
                                    SortAlgorithm algorithm = SortAlgorithm.Merge)
    {
        ValidatePercentile(percentile);
        return PercentileOfSorted(SortedCopy(values, algorithm), percentile);
    }

    public static WindowStats Compute(IEnumerable<double> values, double percentile = 95,
                                      SortAlgorithm algorithm = SortAlgorithm.Merge)
    {
        ValidatePercentile(percentile);
        var sorted = SortedCopy(values, algorithm);

        double sum = 0;
        foreach (var v in sorted) sum += v;

        return new WindowStats(
            Count: sorted.Length,
            Min: sorted[0],
            Max: sorted[^1],
            Mean: sum / sorted.Length,
            Median: PercentileOfSorted(sorted, 50),
            PercentileRank: percentile,
            PercentileValue: PercentileOfSorted(sorted, percentile));
    }

    private static double[] SortedCopy(IEnumerable<double> values, SortAlgorithm algorithm)
    {
        ArgumentNullException.ThrowIfNull(values);

        var copy = values.ToArray(); // copy, so the caller's data is never changed
        if (copy.Length == 0)
            throw new ArgumentException("Window is empty.", nameof(values));

        foreach (var v in copy)
        {
            if (!double.IsFinite(v))
                throw new ArgumentException("Window contains NaN or Infinity.", nameof(values));
        }

        Sorter.Sort(algorithm, copy);
        return copy;
    }

    private static void ValidatePercentile(double percentile)
    {
        if (double.IsNaN(percentile) || percentile < 0 || percentile > 100)
            throw new ArgumentOutOfRangeException(nameof(percentile), "Percentile must be 0..100.");
    }

    private static double PercentileOfSorted(double[] sorted, double percentile)
    {
        if (sorted.Length == 1) return sorted[0];

        double rank = percentile / 100.0 * (sorted.Length - 1);
        int lo = (int)Math.Floor(rank);
        int hi = (int)Math.Ceiling(rank);
        if (lo == hi) return sorted[lo];

        return sorted[lo] + (rank - lo) * (sorted[hi] - sorted[lo]);
    }
}