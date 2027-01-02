using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using SensorMonitor.Core.Alerting;
using SensorMonitor.Core.Collections;
using SensorMonitor.Core.Resilience;
using SensorMonitor.Persistence;
using SensorMonitor.Web.Models;
using CoreAlertEvent = SensorMonitor.Core.Alerting.AlertEvent;

namespace SensorMonitor.Web.Services;

public sealed class PipelineOptions
{
    public Uri MlBaseAddress { get; init; } = new(
        Environment.GetEnvironmentVariable("ML_SERVICE_URL") ?? "http://127.0.0.1:8000/");
    public TimeSpan MlRequestTimeout { get; init; } = TimeSpan.FromMilliseconds(2000);
    public int MlWindowSize { get; init; } = int.TryParse(
        Environment.GetEnvironmentVariable("ML_WINDOW_SIZE"), out var ws) ? ws : 30;
    public int MlWindowStride { get; init; } = 5;
    public TimeSpan HealthProbeInterval { get; init; } = TimeSpan.FromSeconds(3);
}

public sealed class PipelineHealthProbeWorker : BackgroundService
{
    private readonly TelemetryPipelineService _pipeline;

    public PipelineHealthProbeWorker(TelemetryPipelineService pipeline)
    {
        _pipeline = pipeline;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        _pipeline.RunHealthProbeLoopAsync(stoppingToken);
}

public sealed class TelemetryPipelineService : IDisposable
{
    private sealed record MlWindowPoint(
        [property: JsonPropertyName("time")] string Time,
        [property: JsonPropertyName("vibration")] double Vibration,
        [property: JsonPropertyName("temp")] double Temp);

    private sealed record MlScoreRequest(
        [property: JsonPropertyName("device_id")] string DeviceId,
        [property: JsonPropertyName("window")] IReadOnlyList<MlWindowPoint> Window);

    private sealed record MlScoreResponse(
        [property: JsonPropertyName("score")] double Score,
        [property: JsonPropertyName("is_anomaly")] bool IsAnomaly,
        [property: JsonPropertyName("model_version")] string? ModelVersion,
        [property: JsonPropertyName("anomaly_type")] string? AnomalyType);

    private sealed class HttpMlInferenceClient : IMlInferenceClient
    {
        private readonly HttpClient _http;
        private readonly Uri _scoreUri;
        private readonly Uri _healthUri;
        private readonly Func<bool> _isForcedOffline;

        public HttpMlInferenceClient(HttpClient http, Uri baseAddress, Func<bool> isForcedOffline)
        {
            _http = http;
            _scoreUri = new Uri(baseAddress, "score");
            _healthUri = new Uri(baseAddress, "health");
            _isForcedOffline = isForcedOffline;
        }

        public async Task<InferenceScoreResponse> ScoreWindowAsync(InferenceWindowRequest request, CancellationToken ct = default)
        {
            if (_isForcedOffline())
                throw new HttpRequestException("ML service manually disabled via Plant Controls.");

            var points = request.Samples
                .Select(p => new MlWindowPoint(p.Timestamp.ToString("O"), p.Vibration, p.Temperature))
                .ToList();
            using var res = await _http.PostAsJsonAsync(_scoreUri, new MlScoreRequest(request.DeviceId, points), ct);
            res.EnsureSuccessStatusCode();
            var dto = await res.Content.ReadFromJsonAsync<MlScoreResponse>(cancellationToken: ct)
                ?? throw new InvalidOperationException("Empty ML /score response.");
            return new InferenceScoreResponse(dto.Score, dto.IsAnomaly, dto.ModelVersion ?? "lstm-ae-v1", dto.AnomalyType);
        }

        public async Task<bool> IsHealthyAsync(CancellationToken ct)
        {
            if (_isForcedOffline())
                return false;

            try
            {
                using var res = await _http.GetAsync(_healthUri, ct);
                return res.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }
    }

    private readonly ForgeGuardRepository _repo;
    private readonly IWindowQueryService _queries;
    private readonly ILiveTelemetryBroadcaster _broadcaster;
    private readonly PipelineOptions _options;
    private readonly ILogger<TelemetryPipelineService>? _logger;
    private readonly HttpClient _mlHttp;
    private readonly HttpMlInferenceClient _mlClient;

    private readonly MachineAlertCoordinator _coordinator = new();
    private readonly AlertHistory<CoreAlertEvent> _liveAlerts = new(
        a => a.MachineId, a => (int)a.Severity, capacity: 500);
    private readonly RiskTracker _riskTracker = new();
    private readonly InferenceCircuitBreaker _circuitBreaker;

    private readonly ConcurrentDictionary<string, Queue<SensorSamplePoint>> _mlBuffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _mlSampleCounters = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (double? Vib, double? Temp, DateTimeOffset Seen)> _latestReadings = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _mlSerialLock = new(1, 1);
    private volatile bool _mlForcedOffline;

    public TelemetryPipelineService(
        ForgeGuardRepository repo,
        IWindowQueryService queries,
        ILiveTelemetryBroadcaster broadcaster,
        ILogger<TelemetryPipelineService>? logger = null,
        PipelineOptions? options = null,
        HttpMessageHandler? mlHttpHandler = null)
    {
        _repo = repo;
        _queries = queries;
        _broadcaster = broadcaster;
        _logger = logger;
        _options = options ?? new PipelineOptions();

        _mlHttp = mlHttpHandler is null ? new HttpClient() : new HttpClient(mlHttpHandler);
        _mlHttp.Timeout = TimeSpan.FromSeconds(10);
        _mlClient = new HttpMlInferenceClient(_mlHttp, _options.MlBaseAddress, () => _mlForcedOffline);

        _circuitBreaker = new InferenceCircuitBreaker(
            _mlClient,
            _ => false, // Fast-tier threshold alerts run immediately on ingestion (FR-05).
            new CircuitBreakerOptions
            {
                FailureThreshold = 3,
                CooldownDuration = TimeSpan.FromSeconds(15),
                PerRequestTimeout = _options.MlRequestTimeout,
                MaxQueueCapacity = 200,
                MaxWindowAge = TimeSpan.FromMinutes(10),
            });

        _circuitBreaker.MlServiceAvailabilityChanged += online =>
        {
            _logger?.LogInformation("ML service availability changed: {Online}", online);
            _ = BroadcastAllMachineStatusesAsync();
        };

        ReloadThresholdsFromDb();
    }

    public InferenceCircuitBreaker CircuitBreaker => _circuitBreaker;
    public RiskTracker RiskTracker => _riskTracker;
    public AlertHistory<CoreAlertEvent> LiveAlerts => _liveAlerts;
    public bool IsMlOnline => _circuitBreaker.IsMlServiceOnline && !_mlForcedOffline;
    public bool IsMlForcedOffline => _mlForcedOffline;

    public void SetMlForcedOffline(bool offline)
    {
        _mlForcedOffline = offline;
        _logger?.LogInformation("ML service manual override set to forcedOffline={Offline}", offline);
        _ = BroadcastAllMachineStatusesAsync();
    }

    public void ReloadThresholdsFromDb()
    {
        foreach (string m in new[] { "pump1", "pump2", "pump3" })
            _coordinator.RegisterMachine(m, $"Pump {m[^1]}", "line1");

        var rows = _repo.ListThresholdsWithSensors();
        foreach (var row in rows)
        {
            _coordinator.RegisterMachine(row.MachineId, $"Pump {row.MachineId[^1]}", "line1");
            if (row.ThresholdId > 0 && row.WarningLimit >= 0 && row.CriticalLimit >= row.WarningLimit)
            {
                _coordinator.ConfigureSensorThreshold(new SensorThresholdConfig(
                    row.MachineId,
                    row.SensorType,
                    row.WarningLimit,
                    row.CriticalLimit,
                    TimeSpan.FromSeconds(row.CooldownSeconds)));
            }
            else
            {
                _coordinator.RemoveSensorThreshold(row.MachineId, row.SensorType);
            }
        }
    }

    public IReadOnlyList<object> GetDashboardSnapshot()
    {
        var machines = _repo.ListMachines();
        var sensors = _repo.ListSensors();
        return machines.Select(m =>
        {
            _latestReadings.TryGetValue(m.MachineId, out var latest);
            var machineSensors = sensors.Where(s => s.MachineId.Equals(m.MachineId, StringComparison.OrdinalIgnoreCase)).ToList();
            bool anyOffline = machineSensors.Any(s => string.Equals(s.Status, "offline", StringComparison.OrdinalIgnoreCase));
            var status = anyOffline
                ? MachineOperationalState.SensorOffline
                : _riskTracker.GetState(m.MachineId);

            return (object)new
            {
                device_id = m.MachineId,
                display_name = m.DisplayName,
                status = status.ToString(),
                vibration = latest.Vib,
                temperature = latest.Temp,
                anomaly_score = _riskTracker.GetLatestScore(m.MachineId),
                ml_service_online = _circuitBreaker.IsMlServiceOnline,
                last_seen_utc = m.LastSeenUtc,
            };
        }).ToList();
    }

    public async Task HandleTelemetryAsync(TelemetryEvent telemetry)
    {
        string machineId = telemetry.DeviceId.Trim().ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;

        _queries.Ingest(telemetry);
        _latestReadings[machineId] = (telemetry.Vibration, telemetry.Temp, now);

        // FR-07: If machine was SensorOffline, receiving telemetry restores online status.
        var (_, restoredState, wasRestored) = _riskTracker.MarkOnline(machineId);
        if (wasRestored)
        {
            _repo.UpdateAllMachineSensorsStatus(machineId, "online");
            _repo.UpdateMachineStatus(machineId, restoredState.ToString(), now);
            await BroadcastStatusAsync(machineId, restoredState);
        }
        else
        {
            _repo.UpdateMachineStatus(machineId, _riskTracker.GetState(machineId).ToString(), now);
        }

        // FR-05: Fast-tier threshold evaluation (independent of ML service).
        var outcome = _coordinator.ProcessTelemetry(machineId, telemetry.Vibration, telemetry.Temp, now);

        var sensorMap = _repo.ListSensors(machineId).ToDictionary(s => s.SensorType, s => s.SensorId, StringComparer.OrdinalIgnoreCase);
        foreach (var alert in outcome.RaisedAlerts)
        {
            long? sensorId = sensorMap.TryGetValue(alert.SensorType, out var sid) ? sid : null;
            await PersistAndBroadcastAlertAsync(alert, sensorId);
        }

        await _broadcaster.PublishTelemetryAsync(telemetry);

        // FR-06: Accumulate rolling window and score asynchronously once full.
        var buffer = _mlBuffers.GetOrAdd(machineId, _ => new Queue<SensorSamplePoint>());
        List<SensorSamplePoint>? readyWindow = null;
        lock (buffer)
        {
            buffer.Enqueue(new SensorSamplePoint(new DateTimeOffset(DateTime.SpecifyKind(telemetry.Time, DateTimeKind.Utc)), telemetry.Vibration, telemetry.Temp));
            while (buffer.Count > _options.MlWindowSize)
                buffer.Dequeue();

            int count = _mlSampleCounters.AddOrUpdate(machineId, 1, (_, c) => c + 1);
            if (buffer.Count == _options.MlWindowSize && count % _options.MlWindowStride == 0)
                readyWindow = buffer.ToList();
        }

        if (readyWindow is not null)
        {
            _ = ScoreWindowAsync(machineId, readyWindow);
        }
    }

    public async Task HandleStatusAsync(string deviceId, string status, string source, DateTimeOffset timestampUtc)
    {
        string machineId = deviceId.Trim().ToLowerInvariant();
        string normalized = status.Trim().ToLowerInvariant();

        if (normalized == "offline")
        {
            _repo.UpdateAllMachineSensorsStatus(machineId, "offline");
            var (_, nextState, changed) = _riskTracker.MarkOffline(machineId);
            _repo.UpdateMachineStatus(machineId, nextState.ToString(), timestampUtc);

            if (changed)
            {
                var alert = new CoreAlertEvent(
                    Guid.NewGuid(),
                    machineId,
                    "lwt",
                    AlertCategory.SensorOffline,
                    AlertSeverity.Warning,
                    $"Sensor disconnected (MQTT Last Will, source={source}).",
                    null,
                    null,
                    timestampUtc);
                await PersistAndBroadcastAlertAsync(alert, null);
                await BroadcastStatusAsync(machineId, nextState);
            }
        }
        else if (normalized == "online")
        {
            _repo.UpdateAllMachineSensorsStatus(machineId, "online");
            var (_, nextState, changed) = _riskTracker.MarkOnline(machineId);
            _repo.UpdateMachineStatus(machineId, nextState.ToString(), timestampUtc);
            if (changed)
                await BroadcastStatusAsync(machineId, nextState);
        }
    }

    private async Task ScoreWindowAsync(string machineId, IReadOnlyList<SensorSamplePoint> points)
    {
        await _mlSerialLock.WaitAsync();
        try
        {
            var req = new InferenceWindowRequest(machineId, points[^1].Timestamp, points);
            var res = await _circuitBreaker.ExecuteAsync(req);

            if (res.ScoredByMl && res.MlResponse is not null)
            {
                await ApplyMlResultAsync(machineId, points[0].Timestamp, points[^1].Timestamp, res.MlResponse);
            }

            if (_circuitBreaker.QueueDepth > 0 && _circuitBreaker.IsMlServiceOnline)
            {
                await DrainPendingAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "ML scoring step failed for {MachineId}", machineId);
        }
        finally
        {
            _mlSerialLock.Release();
        }
    }

    private async Task DrainPendingAsync(CancellationToken ct)
    {
        var drainedItems = new List<(InferenceWindowRequest Req, InferenceScoreResponse Resp)>();
        await _circuitBreaker.DrainQueuedWindowsAsync((req, resp) => drainedItems.Add((req, resp)), ct);
        foreach (var (req, resp) in drainedItems)
        {
            await ApplyMlResultAsync(
                req.DeviceId,
                req.Samples[0].Timestamp,
                req.Samples[^1].Timestamp,
                resp);
        }
    }

    private async Task ApplyMlResultAsync(
        string machineId,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc,
        InferenceScoreResponse score)
    {
        var (prev, current, changed) = _riskTracker.RecordScore(machineId, score.AnomalyScore, score.IsAnomaly);
        string riskText = current == MachineOperationalState.SensorOffline ? "Normal" : current.ToString();

        _repo.InsertPrediction(
            machineId,
            windowStartUtc,
            windowEndUtc,
            score.AnomalyScore,
            score.IsAnomaly,
            score.ModelVersion,
            riskText);

        if (score.IsAnomaly)
        {
            string kindTag = string.IsNullOrWhiteSpace(score.AnomalyType) ? string.Empty : $" [{score.AnomalyType}]";
            var deepAlert = new CoreAlertEvent(
                Guid.NewGuid(),
                machineId,
                "lstm",
                AlertCategory.DeepAnomaly,
                AlertSeverity.Warning,
                $"Deep anomaly detected{kindTag} (score={score.AnomalyScore:F4}, model={score.ModelVersion}).",
                score.AnomalyScore,
                null,
                DateTimeOffset.UtcNow);
            await PersistAndBroadcastAlertAsync(deepAlert, null);
        }

        // Always broadcast updated anomaly score & state so dashboards update live without refresh.
        await BroadcastStatusAsync(machineId, current);

        if (changed)
        {
            _repo.UpdateMachineStatus(machineId, current.ToString(), DateTimeOffset.UtcNow);

            if (current > prev && current is MachineOperationalState.Warning or MachineOperationalState.Critical)
            {
                var sev = current == MachineOperationalState.Critical ? AlertSeverity.Critical : AlertSeverity.Warning;
                var riskAlert = new CoreAlertEvent(
                    Guid.NewGuid(),
                    machineId,
                    "risk",
                    AlertCategory.FailureRisk,
                    sev,
                    $"Failure risk escalated {prev} -> {current} (score={score.AnomalyScore:F4}).",
                    score.AnomalyScore,
                    null,
                    DateTimeOffset.UtcNow);
                await PersistAndBroadcastAlertAsync(riskAlert, null);
            }
        }
    }

    private async Task PersistAndBroadcastAlertAsync(CoreAlertEvent alert, long? sensorId)
    {
        _liveAlerts.Add(alert);

        string dbCategory = alert.Category switch
        {
            AlertCategory.Threshold => AlertCategories.Threshold,
            AlertCategory.DeepAnomaly => AlertCategories.DeepAnomaly,
            AlertCategory.FailureRisk => AlertCategories.FailureRisk,
            AlertCategory.SensorOffline => AlertCategories.SensorOffline,
            _ => AlertCategories.Threshold,
        };

        _repo.InsertAlert(new AlertEntity(
            alert.AlertId,
            alert.MachineId,
            sensorId,
            dbCategory,
            alert.Severity.ToString(),
            alert.Message,
            alert.ObservedValue,
            alert.ThresholdValue,
            alert.CreatedAtUtc));

        await _broadcaster.PublishAlertAsync(new SensorMonitor.Web.Models.AlertEvent(
            alert.AlertId.ToString(),
            alert.MachineId,
            alert.SensorType,
            dbCategory,
            alert.Severity.ToString(),
            alert.Message,
            alert.CreatedAtUtc.UtcDateTime));
    }

    private Task BroadcastStatusAsync(string machineId, MachineOperationalState state) =>
        _broadcaster.PublishMachineStatusAsync(new MachineStatusEvent(
            machineId,
            state.ToString(),
            _riskTracker.GetLatestScore(machineId),
            IsMlOnline,
            DateTime.UtcNow));

    private async Task BroadcastAllMachineStatusesAsync()
    {
        foreach (string id in new[] { "pump1", "pump2", "pump3" })
            await BroadcastStatusAsync(id, _riskTracker.GetState(id));
    }

    public async Task RunHealthProbeLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_options.HealthProbeInterval, stoppingToken);
                if (_circuitBreaker.State != CircuitState.Closed)
                {
                    bool healthy = await _mlClient.IsHealthyAsync(stoppingToken);
                    if (healthy)
                    {
                        await _mlSerialLock.WaitAsync(stoppingToken);
                        try
                        {
                            // Probe through ExecuteAsync so Open -> HalfOpen -> Closed transitions once cooldown expires.
                            var probeEntry = _mlBuffers.FirstOrDefault(kv => kv.Value.Count > 0);
                            if (probeEntry.Key is not null)
                            {
                                List<SensorSamplePoint> probeSamples;
                                lock (probeEntry.Value) probeSamples = probeEntry.Value.ToList();
                                if (probeSamples.Count == _options.MlWindowSize)
                                {
                                    var probeReq = new InferenceWindowRequest(probeEntry.Key, probeSamples[^1].Timestamp, probeSamples);
                                    var probeRes = await _circuitBreaker.ExecuteAsync(probeReq, stoppingToken);
                                    if (probeRes.ScoredByMl && probeRes.MlResponse is not null)
                                    {
                                        await ApplyMlResultAsync(probeEntry.Key, probeSamples[0].Timestamp, probeSamples[^1].Timestamp, probeRes.MlResponse);
                                    }
                                }
                            }

                            if (_circuitBreaker.State == CircuitState.Closed)
                            {
                                await DrainPendingAsync(stoppingToken);
                            }
                            await BroadcastAllMachineStatusesAsync();
                        }
                        finally
                        {
                            _mlSerialLock.Release();
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "ML health probe iteration error.");
            }
        }
    }

    public void Dispose()
    {
        _mlHttp.Dispose();
        _mlSerialLock.Dispose();
    }
}
