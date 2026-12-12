using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using SensorMonitor.Core.Channels;
using SensorMonitor.Web.Models;

namespace SensorMonitor.Web.Services;

public sealed record WindowQueryResponse(
    string Machine,
    string Sensor,
    DateTime FromUtc,
    DateTime ToUtc,
    int Count,
    double Max,
    double Min,
    double Sum,
    double Average,
    double SegmentTreeMicroseconds,
    double LinearScanMicroseconds,
    bool MatchesLinearScan);

public sealed record SeriesPoint(DateTime Time, double Value);

public interface IWindowQueryService
{
    void Ingest(TelemetryEvent telemetry);
    IReadOnlyList<string> Machines();
    WindowQueryResponse? QueryLast(string machine, string sensor, int seconds);
    WindowQueryResponse? Query(string machine, string sensor, DateTime fromUtc, DateTime toUtc);
    IReadOnlyList<SeriesPoint> Series(string machine, string sensor, int seconds, int maxPoints);
}

/// <summary>
/// D9: keeps one SensorChannel (CircularBuffer + Segment Tree) per machine and sensor
/// and answers time-window queries in O(log n).
/// </summary>
public sealed class WindowQueryService : IWindowQueryService
{
    public const int DefaultCapacity = 3600; // one hour at 1 reading per second

    private readonly int _capacity;
    private readonly ConcurrentDictionary<(string Machine, string Sensor), SensorChannel> _channels = new();

    public WindowQueryService(int capacity = DefaultCapacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    public static string? NormalizeSensor(string? sensor) => sensor?.Trim().ToLowerInvariant() switch
    {
        "vibration" => "vibration",
        "temp" or "temperature" => "temp",
        _ => null
    };

    public static bool TryParseUtc(string? text, out DateTime utc) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);

    public void Ingest(TelemetryEvent telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        if (string.IsNullOrWhiteSpace(telemetry.DeviceId) ||
            !double.IsFinite(telemetry.Vibration) || !double.IsFinite(telemetry.Temp))
            return;

        var machine = telemetry.DeviceId.Trim().ToLowerInvariant();
        GetOrCreate(machine, "vibration").Ingest(telemetry.Vibration, telemetry.Time);
        GetOrCreate(machine, "temp").Ingest(telemetry.Temp, telemetry.Time);
    }

    public IReadOnlyList<string> Machines() =>
        _channels.Keys.Select(k => k.Machine).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToList();

    public WindowQueryResponse? QueryLast(string machine, string sensor, int seconds)
    {
        var channel = Find(machine, sensor);
        if (channel is null) return null;

        var newest = channel.NewestTimestamp;
        if (newest is null) return null;

        return Run(channel, machine, sensor, newest.Value.AddSeconds(-seconds), newest.Value);
    }

    public WindowQueryResponse? Query(string machine, string sensor, DateTime fromUtc, DateTime toUtc)
    {
        var channel = Find(machine, sensor);
        return channel is null ? null : Run(channel, machine, sensor, fromUtc, toUtc);
    }

    public IReadOnlyList<SeriesPoint> Series(string machine, string sensor, int seconds, int maxPoints)
    {
        var channel = Find(machine, sensor);
        var newest = channel?.NewestTimestamp;
        if (channel is null || newest is null) return Array.Empty<SeriesPoint>();

        var from = newest.Value.AddSeconds(-seconds);
        var inWindow = channel.GetSamplesOldestFirst().Where(s => s.Timestamp >= from).ToList();

        if (maxPoints < 2) maxPoints = 2;
        if (inWindow.Count <= maxPoints)
            return inWindow.Select(s => new SeriesPoint(s.Timestamp, s.Value)).ToList();

        // Too many points for a chart: pick evenly spaced ones (first and newest are kept).
        double step = (inWindow.Count - 1) / (double)(maxPoints - 1);
        var result = new List<SeriesPoint>(maxPoints);
        for (var i = 0; i < maxPoints; i++)
        {
            var s = inWindow[(int)Math.Round(i * step)];
            result.Add(new SeriesPoint(s.Timestamp, s.Value));
        }
        return result;
    }

    // ---------- helpers ----------

    private SensorChannel GetOrCreate(string machine, string sensor) =>
        _channels.GetOrAdd((machine, sensor), key => new SensorChannel(key.Machine, key.Sensor, _capacity));

    private SensorChannel? Find(string machine, string sensor)
    {
        var s = NormalizeSensor(sensor);
        if (s is null || string.IsNullOrWhiteSpace(machine)) return null;
        return _channels.TryGetValue((machine.Trim().ToLowerInvariant(), s), out var channel) ? channel : null;
    }

    private static WindowQueryResponse? Run(SensorChannel channel, string machine, string sensor,
                                            DateTime from, DateTime to)
    {
        // 1) Fast path: binary search (D4) + Segment Tree (D3b).
        var timer = Stopwatch.StartNew();
        var fast = channel.QueryTimeWindow(from, to);
        timer.Stop();
        if (fast is not { } tree) return null;
        double treeMicroseconds = timer.Elapsed.TotalMicroseconds;

        // 2) Reference: plain linear scan over a copy, used to verify and to compare speed.
        timer.Restart();
        int n = 0;
        double max = double.MinValue, min = double.MaxValue, sum = 0;
        foreach (var s in channel.GetSamplesOldestFirst())
        {
            if (s.Timestamp < from || s.Timestamp > to) continue;
            n++;
            sum += s.Value;
            if (s.Value > max) max = s.Value;
            if (s.Value < min) min = s.Value;
        }
        timer.Stop();
        double linearMicroseconds = timer.Elapsed.TotalMicroseconds;

        bool matches = n == tree.SampleCount
                       && max == tree.Max
                       && min == tree.Min
                       && Math.Abs(sum - tree.Sum) <= 1e-6 * Math.Max(1.0, Math.Abs(sum));

        return new WindowQueryResponse(
            machine.Trim().ToLowerInvariant(), NormalizeSensor(sensor)!, from, to,
            tree.SampleCount, tree.Max, tree.Min, tree.Sum, tree.Average,
            treeMicroseconds, linearMicroseconds, matches);
    }
}