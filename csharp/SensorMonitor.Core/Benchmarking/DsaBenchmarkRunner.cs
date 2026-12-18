using System.Diagnostics;
using System.Text;
using SensorMonitor.Core.SegmentTrees;

namespace SensorMonitor.Core.Benchmarking;

public sealed record RangeQueryBenchmarkRow(
    int InputSize,
    int QueryCount,
    int Repetitions,
    double SegmentTreeBuildUs,
    double SegmentTreeQueriesMedianUs,
    double LinearScanQueriesMedianUs,
    double SpeedupRatio);

public sealed record SortBenchmarkRow(
    string Algorithm,
    string Distribution,
    int InputSize,
    int Repetitions,
    double MedianUs,
    double MeanUs,
    double MinUs);

/// <summary>
/// Repeatable empirical benchmark suite (Task D8) comparing:
/// 1) SegmentTree O(log n) range queries vs. O(n) linear array scans
/// 2) Merge, Quick, Insertion, Bubble, and Selection Sort across input sizes and distributions.
/// </summary>
public static class DsaBenchmarkRunner
{
    public static IReadOnlyList<RangeQueryBenchmarkRow> RunRangeQueryBenchmarks(
        int[]? inputSizes = null,
        int queryCount = 1000,
        int repetitions = 7,
        int seed = 42)
    {
        inputSizes ??= new[] { 1_000, 5_000, 10_000, 50_000, 100_000 };
        var rng = new Random(seed);
        var results = new List<RangeQueryBenchmarkRow>();

        foreach (int n in inputSizes)
        {
            double[] data = new double[n];
            for (int i = 0; i < n; i++)
            {
                data[i] = Math.Round(rng.NextDouble() * 100.0, 4);
            }

            (int L, int R)[] queries = new (int L, int R)[queryCount];
            for (int q = 0; q < queryCount; q++)
            {
                int a = rng.Next(0, n);
                int b = rng.Next(0, n);
                queries[q] = a <= b ? (a, b) : (b, a);
            }

            // Unmeasured JIT warm-up pass
            var warmupTree = new SegmentTree();
            warmupTree.Build(data);
            _ = warmupTree.QueryMax(0, n - 1);
            _ = LinearScanMax(data, 0, n - 1);

            double[] buildSamplesUs = new double[repetitions];
            double[] treeQuerySamplesUs = new double[repetitions];
            double[] linearQuerySamplesUs = new double[repetitions];

            for (int rep = 0; rep < repetitions; rep++)
            {
                var sw = Stopwatch.StartNew();
                var tree = new SegmentTree();
                tree.Build(data);
                sw.Stop();
                buildSamplesUs[rep] = sw.Elapsed.TotalMicroseconds;

                double sinkTree = 0;
                sw.Restart();
                for (int q = 0; q < queryCount; q++)
                {
                    var (l, r) = queries[q];
                    sinkTree += tree.QueryMax(l, r) + tree.QueryMin(l, r) + tree.QuerySum(l, r);
                }
                sw.Stop();
                treeQuerySamplesUs[rep] = sw.Elapsed.TotalMicroseconds;

                double sinkLinear = 0;
                sw.Restart();
                for (int q = 0; q < queryCount; q++)
                {
                    var (l, r) = queries[q];
                    sinkLinear += LinearScanMax(data, l, r) + LinearScanMin(data, l, r) + LinearScanSum(data, l, r);
                }
                sw.Stop();
                linearQuerySamplesUs[rep] = sw.Elapsed.TotalMicroseconds;

                if (Math.Abs(sinkTree - sinkLinear) > 1e-3)
                {
                    throw new InvalidOperationException("SegmentTree and LinearScan outputs diverged.");
                }
            }

            double medianBuild = Median(buildSamplesUs);
            double medianTree = Median(treeQuerySamplesUs);
            double medianLinear = Median(linearQuerySamplesUs);
            double speedup = medianTree > 0 ? medianLinear / medianTree : 0;

            results.Add(new RangeQueryBenchmarkRow(
                n,
                queryCount,
                repetitions,
                Math.Round(medianBuild, 2),
                Math.Round(medianTree, 2),
                Math.Round(medianLinear, 2),
                Math.Round(speedup, 2)));
        }

        return results;
    }

    public static IReadOnlyList<SortBenchmarkRow> RunSortingBenchmarks(
        int[]? inputSizes = null,
        int repetitions = 5,
        int seed = 42)
    {
        inputSizes ??= new[] { 100, 500, 1_000, 2_500, 5_000 };
        var algorithms = new (string Name, Action<double[]> Sort)[]
        {
            ("MergeSort", MergeSort),
            ("QuickSort", QuickSort),
            ("InsertionSort", InsertionSort),
            ("BubbleSort", BubbleSort),
            ("SelectionSort", SelectionSort)
        };

        var distributions = new[] { "Random", "NearlySorted" };
        var rng = new Random(seed);
        var rows = new List<SortBenchmarkRow>();

        foreach (string dist in distributions)
        {
            foreach (int n in inputSizes)
            {
                double[] baseline = GenerateInput(n, dist, rng);

                foreach (var (name, sortFn) in algorithms)
                {
                    double[] warm = (double[])baseline.Clone();
                    sortFn(warm);

                    double[] samplesUs = new double[repetitions];
                    for (int rep = 0; rep < repetitions; rep++)
                    {
                        double[] copy = (double[])baseline.Clone();
                        var sw = Stopwatch.StartNew();
                        sortFn(copy);
                        sw.Stop();
                        samplesUs[rep] = sw.Elapsed.TotalMicroseconds;
                    }

                    rows.Add(new SortBenchmarkRow(
                        name,
                        dist,
                        n,
                        repetitions,
                        Math.Round(Median(samplesUs), 2),
                        Math.Round(samplesUs.Average(), 2),
                        Math.Round(samplesUs.Min(), 2)));
                }
            }
        }

        return rows;
    }

    public static string FormatRangeQueryCsv(IEnumerable<RangeQueryBenchmarkRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("InputSize,QueryCount,Repetitions,SegmentTreeBuildUs,SegmentTreeQueriesMedianUs,LinearScanQueriesMedianUs,SpeedupRatio");
        foreach (var r in rows)
        {
            sb.AppendLine($"{r.InputSize},{r.QueryCount},{r.Repetitions},{r.SegmentTreeBuildUs},{r.SegmentTreeQueriesMedianUs},{r.LinearScanQueriesMedianUs},{r.SpeedupRatio}");
        }
        return sb.ToString();
    }

    public static string FormatSortingCsv(IEnumerable<SortBenchmarkRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Algorithm,Distribution,InputSize,Repetitions,MedianUs,MeanUs,MinUs");
        foreach (var r in rows)
        {
            sb.AppendLine($"{r.Algorithm},{r.Distribution},{r.InputSize},{r.Repetitions},{r.MedianUs},{r.MeanUs},{r.MinUs}");
        }
        return sb.ToString();
    }

    private static double[] GenerateInput(int n, string distribution, Random rng)
    {
        double[] arr = new double[n];
        if (distribution == "NearlySorted")
        {
            for (int i = 0; i < n; i++) arr[i] = i * 0.1;
            int swaps = Math.Max(1, n / 20);
            for (int s = 0; s < swaps; s++)
            {
                int i = rng.Next(0, n - 1);
                (arr[i], arr[i + 1]) = (arr[i + 1], arr[i]);
            }
        }
        else
        {
            for (int i = 0; i < n; i++) arr[i] = rng.NextDouble() * 1000.0;
        }
        return arr;
    }

    private static double Median(double[] values)
    {
        double[] sorted = (double[])values.Clone();
        Array.Sort(sorted);
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 0
            ? (sorted[mid - 1] + sorted[mid]) / 2.0
            : sorted[mid];
    }

    public static double LinearScanMax(double[] arr, int l, int r)
    {
        double max = double.NegativeInfinity;
        for (int i = l; i <= r; i++) if (arr[i] > max) max = arr[i];
        return max;
    }

    public static double LinearScanMin(double[] arr, int l, int r)
    {
        double min = double.PositiveInfinity;
        for (int i = l; i <= r; i++) if (arr[i] < min) min = arr[i];
        return min;
    }

    public static double LinearScanSum(double[] arr, int l, int r)
    {
        double sum = 0;
        for (int i = l; i <= r; i++) sum += arr[i];
        return sum;
    }

    public static void BubbleSort(double[] arr)
    {
        for (int i = 0; i < arr.Length - 1; i++)
        {
            bool swapped = false;
            for (int j = 0; j < arr.Length - i - 1; j++)
            {
                if (arr[j] > arr[j + 1])
                {
                    (arr[j], arr[j + 1]) = (arr[j + 1], arr[j]);
                    swapped = true;
                }
            }
            if (!swapped) break;
        }
    }

    public static void SelectionSort(double[] arr)
    {
        for (int i = 0; i < arr.Length - 1; i++)
        {
            int minIdx = i;
            for (int j = i + 1; j < arr.Length; j++)
            {
                if (arr[j] < arr[minIdx]) minIdx = j;
            }
            if (minIdx != i) (arr[i], arr[minIdx]) = (arr[minIdx], arr[i]);
        }
    }

    public static void InsertionSort(double[] arr)
    {
        for (int i = 1; i < arr.Length; i++)
        {
            double key = arr[i];
            int j = i - 1;
            while (j >= 0 && arr[j] > key)
            {
                arr[j + 1] = arr[j];
                j--;
            }
            arr[j + 1] = key;
        }
    }

    public static void MergeSort(double[] arr)
    {
        if (arr.Length <= 1) return;
        double[] temp = new double[arr.Length];
        MergeSortCore(arr, temp, 0, arr.Length - 1);
    }

    private static void MergeSortCore(double[] arr, double[] temp, int left, int right)
    {
        if (left >= right) return;
        int mid = left + (right - left) / 2;
        MergeSortCore(arr, temp, left, mid);
        MergeSortCore(arr, temp, mid + 1, right);

        int i = left, j = mid + 1, k = left;
        while (i <= mid && j <= right)
            temp[k++] = arr[i] <= arr[j] ? arr[i++] : arr[j++];
        while (i <= mid) temp[k++] = arr[i++];
        while (j <= right) temp[k++] = arr[j++];
        Array.Copy(temp, left, arr, left, right - left + 1);
    }

    public static void QuickSort(double[] arr)
    {
        if (arr.Length <= 1) return;
        QuickSortCore(arr, 0, arr.Length - 1);
    }

    private static void QuickSortCore(double[] arr, int low, int high)
    {
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (arr[mid] < arr[low]) (arr[low], arr[mid]) = (arr[mid], arr[low]);
            if (arr[high] < arr[low]) (arr[low], arr[high]) = (arr[high], arr[low]);
            if (arr[mid] < arr[high]) (arr[mid], arr[high]) = (arr[high], arr[mid]);

            double pivot = arr[high];
            int i = low - 1;
            for (int j = low; j < high; j++)
            {
                if (arr[j] <= pivot)
                {
                    i++;
                    (arr[i], arr[j]) = (arr[j], arr[i]);
                }
            }
            int p = i + 1;
            (arr[p], arr[high]) = (arr[high], arr[p]);

            if (p - low < high - p)
            {
                QuickSortCore(arr, low, p - 1);
                low = p + 1;
            }
            else
            {
                QuickSortCore(arr, p + 1, high);
                high = p - 1;
            }
        }
    }
}
