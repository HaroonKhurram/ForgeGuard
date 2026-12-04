using SensorMonitor.Core.Benchmarking;

namespace SensorMonitor.Tests.Benchmarking;

public class DsaBenchmarkTests
{
    [Fact]
    public void AllFiveSortingAlgorithms_ProduceIdenticalAscendingOrder()
    {
        double[] input = { 42.5, -3.1, 19.0, 19.0, 0.0, 99.8, 7.2, -15.4 };
        double[] expected = (double[])input.Clone();
        Array.Sort(expected);

        Action<double[]>[] sorts =
        {
            DsaBenchmarkRunner.MergeSort,
            DsaBenchmarkRunner.QuickSort,
            DsaBenchmarkRunner.InsertionSort,
            DsaBenchmarkRunner.BubbleSort,
            DsaBenchmarkRunner.SelectionSort
        };

        foreach (var sort in sorts)
        {
            double[] copy = (double[])input.Clone();
            sort(copy);
            Assert.Equal(expected, copy);
        }
    }

    [Fact]
    public void RunRangeQueryBenchmarks_SegmentTreeOutperformsLinearScanAtScale()
    {
        var rows = DsaBenchmarkRunner.RunRangeQueryBenchmarks(
            inputSizes: new[] { 1_000, 5_000, 10_000, 50_000, 100_000 },
            queryCount: 500,
            repetitions: 5);

        Assert.Equal(5, rows.Count);
        Assert.All(rows, r => Assert.True(r.SegmentTreeQueriesMedianUs > 0 && r.LinearScanQueriesMedianUs > 0));
        Assert.True(rows[^1].SpeedupRatio > 5.0, $"Expected >5x speedup at N=100,000, got {rows[^1].SpeedupRatio}x");

        string outDir = Path.Combine(AppContext.BaseDirectory, "benchmark-results");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(
            Path.Combine(outDir, "d8_range_queries.csv"),
            DsaBenchmarkRunner.FormatRangeQueryCsv(rows));
    }

    [Fact]
    public void RunSortingBenchmarks_ExportsCsvAcrossDistributions()
    {
        var rows = DsaBenchmarkRunner.RunSortingBenchmarks(
            inputSizes: new[] { 100, 500, 1_000, 2_500, 5_000 },
            repetitions: 3);

        Assert.Equal(50, rows.Count);

        string outDir = Path.Combine(AppContext.BaseDirectory, "benchmark-results");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(
            Path.Combine(outDir, "d8_sorting.csv"),
            DsaBenchmarkRunner.FormatSortingCsv(rows));
    }
}
