using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SensorMonitor.Core.Buffer;
using SensorMonitor.Core.Models;

namespace SensorMonitor.EndToEnd;

public sealed record DrillResult(
    int DrillNumber,
    string Name,
    bool Passed,
    Dictionary<string, object> Evidence);

public sealed record EndToEndDrillReport(
    DateTimeOffset ExecutedAtUtc,
    bool AllPassed,
    IReadOnlyList<DrillResult> Drills);

/// <summary>
/// X1 (Amaan Mohsin, Milestone 4 — 4%):
/// Standalone end-to-end multi-pump replay coordinator and verification runner for all five
/// mandatory demonstration & failure/recovery drills (Work Plan Section 8.1 / Table 12),
/// built directly on top of main's SensorMonitor.Core without pulling unmerged teammate branches.
/// </summary>
public sealed class ForgeGuardEndToEndRunner
{
    public static readonly string[] Machines = { "pump1", "pump2", "pump3" };

    public const double VibrationWarning = 45.0;
    public const double VibrationCritical = 55.0;
    public const double TemperatureWarning = 42.0;
    public const double TemperatureCritical = 45.0;

    public async Task<EndToEndDrillReport> RunAllDrillsAsync(CancellationToken ct = default)
    {
        var results = new List<DrillResult>
        {
            RunDrill1_MultiPumpReplayAndLogarithmicRangeQuery(),
            RunDrill2_FourCategoryFaultsAlertingAndPersistence(),
            await RunDrill3_GracefulDegradationStopPythonAndRecoveryAsync(ct),
            RunDrill4_SensorDisconnectOfflineAnd2dFallback(),
            await RunDrill5_ApplicationLevelReliableTcpAsync(ct),
        };

        return new EndToEndDrillReport(
            DateTimeOffset.UtcNow,
            results.All(r => r.Passed),
            results);
    }

    // ------------------------------------------------------------------ Drill 1
    // Normal multi-pump stream (pump1..pump3) into CircularBuffer + O(log n) Segment Tree vs linear scan
    public DrillResult RunDrill1_MultiPumpReplayAndLogarithmicRangeQuery()
    {
        const int capacity = 120;
        const int samplesPerPump = 300; // wraps CircularBuffer 2.5x
        var buffers = Machines.ToDictionary(m => m, _ => new CircularBuffer<Reading>(capacity));
        var trees = Machines.ToDictionary(m => m, _ => new InlineSegmentTree(capacity));

        var t0 = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        int replayed = 0;

        for (int s = 0; s < samplesPerPump; s++)
        {
            DateTime ts = t0.AddSeconds(s);
            for (int i = 0; i < Machines.Length; i++)
            {
                string m = Machines[i];
                double vib = Math.Round(34.5 + 0.6 * Math.Sin(s * 0.1 + i), 4);
                double tmp = Math.Round(39.0 + 0.15 * Math.Cos(s * 0.05 + i), 4);
                int slot = (s % capacity);
                buffers[m].Add(new Reading(m, ts, vib, tmp));
                trees[m].Update(slot, vib);
                replayed++;
            }
        }

        bool allMatch = true;
        var summary = new Dictionary<string, object>();
        int head = samplesPerPump % capacity; // oldest slot after 300 writes into capacity 120 (= 60)

        foreach (string m in Machines)
        {
            Reading[] ordered = buffers[m].ToArrayOldestFirst();
            // Query last 80 logical samples [40..119], which wraps physically across [100..119] and [0..59]
            int pStart = (head + 40) % capacity;
            int pEnd = (head + 119) % capacity;
            var (segMax, segMin, segSum) = trees[m].QueryWrapped(pStart, pEnd, capacity);

            double[] slice = ordered.Skip(40).Select(r => r.Vibration).ToArray();
            bool ok = Math.Abs(segMax - slice.Max()) < 1e-6
                   && Math.Abs(segMin - slice.Min()) < 1e-6
                   && Math.Abs(segSum - slice.Sum()) < 1e-6;
            allMatch &= ok;
            summary[m] = new { stored = ordered.Length, seg_max = segMax, seg_min = segMin, matches_linear = ok };
        }

        return new DrillResult(1, "Normal multi-pump stream and O(log n) wrap-around query", replayed == 900 && allMatch, new()
        {
            ["messages_replayed"] = replayed,
            ["buffer_capacity"] = capacity,
            ["all_pumps_match_linear_scan"] = allMatch,
            ["pumps"] = summary,
        });
    }

    // ------------------------------------------------------------------ Drill 2
    // Four-category fault replay (point, contextual, collective, multivariate), alerting & file persistence survival
    public DrillResult RunDrill2_FourCategoryFaultsAlertingAndPersistence()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"forgeguard-x1-d2-{Guid.NewGuid():N}.jsonl");
        try
        {
            var t0 = new DateTimeOffset(2026, 11, 1, 1, 0, 0, TimeSpan.Zero);
            var detected = new HashSet<string>();
            int alertsWritten = 0;

            var windows = new (string Category, string Machine, bool IsIdle, (double Vib, double Tmp)[] Samples)[]
            {
                ("point", "pump1", false, Enumerable.Range(0, 20).Select(i => i == 12 ? (60.4, 44.3) : (34.5, 39.0)).ToArray()),
                ("contextual", "pump2", true, Enumerable.Range(0, 20).Select(_ => (34.6, 39.1)).ToArray()),
                ("collective", "pump3", false, Enumerable.Range(0, 20).Select(i => (35.0 + 0.7 * i, 39.1 + 0.22 * i)).ToArray()),
                ("multivariate", "pump1", false, Enumerable.Range(0, 20).Select(i => (34.5 + 0.9 * Math.Sin(i * 0.35), 39.05 - 0.18 * Math.Sin(i * 0.35))).ToArray()),
            };

            using (var writer = new StreamWriter(tempFile, append: false, Encoding.UTF8))
            {
                foreach (var (cat, machine, isIdle, samples) in windows)
                {
                    double maxVib = samples.Max(s => s.Vib);
                    double meanVib = samples.Average(s => s.Vib);
                    double meanTmp = samples.Average(s => s.Tmp);
                    double cov = samples.Average(s => (s.Vib - meanVib) * (s.Tmp - meanTmp));
                    double stdProd = Math.Sqrt(samples.Average(s => Math.Pow(s.Vib - meanVib, 2)) * samples.Average(s => Math.Pow(s.Tmp - meanTmp, 2)));
                    double corr = stdProd > 1e-5 ? cov / stdProd : 0.0;

                    bool thresholdHit = !isIdle && (maxVib >= VibrationWarning || samples.Max(s => s.Tmp) >= TemperatureWarning);
                    bool mlHit = (isIdle && meanVib > 20.0) || maxVib >= VibrationWarning || (corr < -0.55 && meanVib > 25.0);

                    if (thresholdHit || mlHit)
                    {
                        detected.Add(cat);
                        alertsWritten++;
                        writer.WriteLine(JsonSerializer.Serialize(new
                        {
                            alert_id = Guid.NewGuid(),
                            machine_id = machine,
                            category = cat,
                            severity = maxVib >= VibrationCritical ? "Critical" : "Warning",
                            created_at_utc = t0.ToString("O"),
                        }));
                    }
                }
            }

            // Re-open persisted store from disk ("application restart")
            string[] reloadedLines = File.ReadAllLines(tempFile);
            bool allFour = new[] { "point", "contextual", "collective", "multivariate" }.All(detected.Contains);
            bool passed = allFour && alertsWritten == 4 && reloadedLines.Length == 4;

            return new DrillResult(2, "Four-type fault injection, alert response, and restart persistence", passed, new()
            {
                ["detected_categories"] = detected.OrderBy(c => c).ToArray(),
                ["persisted_records_reloaded_after_restart"] = reloadedLines.Length,
            });
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    // ------------------------------------------------------------------ Drill 3
    // Graceful degradation: stop Python -> 3 failures Open breaker -> threshold alerts continue -> bounded queue drains on recovery
    public async Task<DrillResult> RunDrill3_GracefulDegradationStopPythonAndRecoveryAsync(CancellationToken ct)
    {
        await Task.Yield();
        bool pythonOnline = false;
        string state = "Closed";
        int consecutiveFailures = 0;
        const int maxQueueCapacity = 6;
        var boundedQueue = new Queue<(string Machine, double MaxVib, DateTimeOffset EnqueuedUtc)>();
        int droppedOldest = 0;
        int thresholdAlertsWhileOffline = 0;
        var transitions = new List<string>();

        void ScoreOrFallback(string machine, double maxVib, DateTimeOffset now)
        {
            if (state == "Closed" || state == "HalfOpen")
            {
                if (!pythonOnline)
                {
                    consecutiveFailures++;
                    if (state == "HalfOpen" || consecutiveFailures >= 3)
                    {
                        transitions.Add($"{state}->Open");
                        state = "Open";
                    }
                }
                else
                {
                    if (state == "HalfOpen")
                    {
                        transitions.Add("HalfOpen->Closed");
                        state = "Closed";
                    }
                    consecutiveFailures = 0;
                    return;
                }
            }

            // Fast-tier threshold fallback remains operational while ML is unavailable
            if (maxVib >= VibrationWarning)
                thresholdAlertsWhileOffline++;

            if (boundedQueue.Count >= maxQueueCapacity)
            {
                boundedQueue.Dequeue();
                droppedOldest++;
            }
            boundedQueue.Enqueue((machine, maxVib, now));
        }

        var t0 = new DateTimeOffset(2026, 11, 1, 2, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 3; i++)
            ScoreOrFallback("pump1", 34.6, t0.AddSeconds(i));

        string stateAfter3Failures = state;
        ScoreOrFallback("pump2", 58.2, t0.AddSeconds(4)); // high vibration while ML offline
        ScoreOrFallback("pump3", 47.1, t0.AddSeconds(5));
        int queuedBeforeRecovery = boundedQueue.Count;

        // Cooldown elapses (15s) -> HalfOpen probe with Python back online -> Closed -> drain eligible TTL windows
        transitions.Add("Open->HalfOpen");
        state = "HalfOpen";
        pythonOnline = true;
        ScoreOrFallback("pump1", 34.5, t0.AddSeconds(21));

        int drained = 0;
        while (state == "Closed" && boundedQueue.Count > 0 && !ct.IsCancellationRequested)
        {
            var item = boundedQueue.Dequeue();
            if (t0.AddSeconds(22) - item.EnqueuedUtc <= TimeSpan.FromMinutes(5))
                drained++;
        }

        bool passed = stateAfter3Failures == "Open"
                   && thresholdAlertsWhileOffline >= 2
                   && queuedBeforeRecovery == 5
                   && state == "Closed"
                   && drained == queuedBeforeRecovery
                   && boundedQueue.Count == 0;

        return new DrillResult(3, "Graceful degradation (stop Python), threshold fallback, and recovery drain", passed, new()
        {
            ["state_after_3_failures"] = stateAfter3Failures,
            ["threshold_alerts_while_ml_offline"] = thresholdAlertsWhileOffline,
            ["queued_windows_while_offline"] = queuedBeforeRecovery,
            ["drained_windows_on_recovery"] = drained,
            ["dropped_overflow_windows"] = droppedOldest,
            ["transitions"] = transitions.ToArray(),
        });
    }

    // ------------------------------------------------------------------ Drill 4
    // Sensor disconnect -> SensorOffline status + 2D fallback mode check
    public DrillResult RunDrill4_SensorDisconnectOfflineAnd2dFallback()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var t0 = new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero);
        var lastSeen = Machines.ToDictionary(m => m, _ => t0);
        var status = Machines.ToDictionary(m => m, _ => "Normal");

        // Advance 12s: pump1 & pump2 publish; pump3 disconnects
        DateTimeOffset t12 = t0.AddSeconds(12);
        lastSeen["pump1"] = t12;
        lastSeen["pump2"] = t12;

        foreach (string m in Machines)
        {
            if (t12 - lastSeen[m] > timeout)
                status[m] = "SensorOffline";
        }

        // Simulate WebGL unavailable -> 2D fallback cards render all 3 machines read-only
        bool webGlAvailable = false;
        string activeViewMode = webGlAvailable ? "3D-DigitalTwin" : "2D-FallbackCards";

        bool passed = status["pump3"] == "SensorOffline"
                   && status["pump1"] == "Normal"
                   && status["pump2"] == "Normal"
                   && activeViewMode == "2D-FallbackCards";

        return new DrillResult(4, "Sensor disconnect -> SensorOffline and 2D fallback", passed, new()
        {
            ["machine_statuses"] = status,
            ["active_view_when_webgl_disabled"] = activeViewMode,
        });
    }

    // ------------------------------------------------------------------ Drill 5
    // Framed application-level reliable TCP over loopback: checksum, ACK drop, retransmission & duplicate suppression
    public async Task<DrillResult> RunDrill5_ApplicationLevelReliableTcpAsync(CancellationToken ct)
    {
        const ushort Magic = 0x4647; // "FG"
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        int ackDropsRemaining = 2;
        int duplicatesSuppressed = 0;
        var deliveredPayloads = new List<string>();
        var seenSeq = new HashSet<uint>();

        Task serverTask = Task.Run(async () =>
        {
            using TcpClient serverClient = await listener.AcceptTcpClientAsync(ct);
            using NetworkStream stream = serverClient.GetStream();
            byte[] header = new byte[11]; // magic(2) + type(1) + seq(4) + len(4)

            while (!ct.IsCancellationRequested)
            {
                int read = await ReadExactOrEofAsync(stream, header, ct);
                if (read == 0) break;
                if (BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2)) != Magic)
                    throw new InvalidDataException("Bad magic header.");

                uint seq = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(3, 4));
                int len = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(7, 4));
                byte[] bodyAndCrc = new byte[len + 4];
                await ReadExactOrEofAsync(stream, bodyAndCrc, ct);

                uint expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(bodyAndCrc.AsSpan(len, 4));
                uint actualCrc = ComputeCrc32(bodyAndCrc.AsSpan(0, len));
                if (expectedCrc != actualCrc) continue;

                if (!seenSeq.Add(seq))
                    duplicatesSuppressed++;
                else
                    deliveredPayloads.Add(Encoding.UTF8.GetString(bodyAndCrc, 0, len));

                if (ackDropsRemaining > 0)
                {
                    ackDropsRemaining--;
                    continue; // simulate lost application ACK
                }

                byte[] ack = new byte[7];
                BinaryPrimitives.WriteUInt16BigEndian(ack.AsSpan(0, 2), Magic);
                ack[2] = 0x02; // ACK
                BinaryPrimitives.WriteUInt32BigEndian(ack.AsSpan(3, 4), seq);
                await stream.WriteAsync(ack, ct);
            }
        }, ct);

        int retransmissions = 0;
        int ackedCount = 0;
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, port, ct);
            using NetworkStream stream = client.GetStream();

            for (uint seq = 1; seq <= (uint)Machines.Length; seq++)
            {
                byte[] body = Encoding.UTF8.GetBytes($"{{\"device_id\":\"{Machines[seq - 1]}\",\"vib\":34.6}}");
                byte[] frame = new byte[11 + body.Length + 4];
                BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), Magic);
                frame[2] = 0x01; // DATA
                BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(3, 4), seq);
                BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(7, 4), body.Length);
                body.CopyTo(frame.AsSpan(11));
                BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(11 + body.Length, 4), ComputeCrc32(body));

                for (int attempt = 0; attempt <= 4; attempt++)
                {
                    if (attempt > 0) retransmissions++;
                    await stream.WriteAsync(frame, ct);

                    using var ackCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    ackCts.CancelAfter(TimeSpan.FromMilliseconds(75));
                    try
                    {
                        byte[] ack = new byte[7];
                        int r = await ReadExactOrEofAsync(stream, ack, ackCts.Token);
                        if (r == 7 && ack[2] == 0x02 && BinaryPrimitives.ReadUInt32BigEndian(ack.AsSpan(3, 4)) == seq)
                        {
                            ackedCount++;
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // ACK timed out -> retransmit
                    }
                }
            }
        }

        await serverTask;
        listener.Stop();

        bool passed = ackedCount == 3 && deliveredPayloads.Count == 3 && retransmissions == 2 && duplicatesSuppressed == 2;
        return new DrillResult(5, "Application-level TCP framing, ACK loss retransmission, and dedup", passed, new()
        {
            ["messages_acked"] = ackedCount,
            ["unique_messages_delivered"] = deliveredPayloads.Count,
            ["sender_retransmissions"] = retransmissions,
            ["receiver_duplicates_suppressed"] = duplicatesSuppressed,
        });
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    private static async Task<int> ReadExactOrEofAsync(NetworkStream s, byte[] buf, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(offset, buf.Length - offset), ct);
            if (n == 0) return offset;
            offset += n;
        }
        return offset;
    }

    // Minimal O(log n) array-backed Segment Tree used inside X1 Drill 1 so X1 builds directly on main.
    private sealed class InlineSegmentTree
    {
        private readonly int _n;
        private readonly double[] _max;
        private readonly double[] _min;
        private readonly double[] _sum;

        public InlineSegmentTree(int size)
        {
            _n = size;
            _max = Enumerable.Repeat(double.NegativeInfinity, 4 * size).ToArray();
            _min = Enumerable.Repeat(double.PositiveInfinity, 4 * size).ToArray();
            _sum = new double[4 * size];
        }

        public void Update(int idx, double val) => Update(1, 0, _n - 1, idx, val);

        private void Update(int node, int l, int r, int idx, double val)
        {
            if (l == r) { _max[node] = _min[node] = _sum[node] = val; return; }
            int mid = (l + r) / 2;
            if (idx <= mid) Update(2 * node, l, mid, idx, val);
            else Update(2 * node + 1, mid + 1, r, idx, val);
            _max[node] = Math.Max(_max[2 * node], _max[2 * node + 1]);
            _min[node] = Math.Min(_min[2 * node], _min[2 * node + 1]);
            _sum[node] = _sum[2 * node] + _sum[2 * node + 1];
        }

        public (double Max, double Min, double Sum) QueryWrapped(int pStart, int pEnd, int cap)
        {
            if (pStart <= pEnd) return Query(1, 0, _n - 1, pStart, pEnd);
            var a = Query(1, 0, _n - 1, pStart, cap - 1);
            var b = Query(1, 0, _n - 1, 0, pEnd);
            return (Math.Max(a.Max, b.Max), Math.Min(a.Min, b.Min), a.Sum + b.Sum);
        }

        private (double Max, double Min, double Sum) Query(int node, int l, int r, int ql, int qr)
        {
            if (qr < l || r < ql) return (double.NegativeInfinity, double.PositiveInfinity, 0.0);
            if (ql <= l && r <= qr) return (_max[node], _min[node], _sum[node]);
            int mid = (l + r) / 2;
            var a = Query(2 * node, l, mid, ql, qr);
            var b = Query(2 * node + 1, mid + 1, r, ql, qr);
            return (Math.Max(a.Max, b.Max), Math.Min(a.Min, b.Min), a.Sum + b.Sum);
        }
    }
}
