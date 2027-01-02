using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.Data.Sqlite;
using SensorMonitor.Core.Resilience;
using SensorMonitor.Ingest;
using SensorMonitor.Persistence;
using SensorMonitor.Web.Auth;
using SensorMonitor.Web.Models;
using SensorMonitor.Web.Services;

namespace SensorMonitor.Tests;

public sealed class SrsComplianceTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;

    public SrsComplianceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "forgeguard-srs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "forgeguard.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private (ForgeGuardDatabase Db, ForgeGuardRepository Repo) OpenRepo()
    {
        var db = new ForgeGuardDatabase(_dbPath);
        db.Migrate();
        var repo = new ForgeGuardRepository(db);
        ForgeGuardSeeder.SeedDefaults(repo);
        ForgeGuardSeeder.SeedDemoUsers(repo);
        return (db, repo);
    }

    [Fact]
    public void JwtTokenService_IssuesAndValidatesRoleClaims_AndRejectsTampering()
    {
        var (_, repo) = OpenRepo();
        var user = repo.Authenticate("engineer@forgeguard.local", "Engineer@123!");
        Assert.NotNull(user);
        Assert.Equal(UserRoles.MaintenanceEngineer, user!.Role);

        var tokens = new JwtTokenService("unit-test-secret-key-at-least-32-bytes-long");
        string jwt = tokens.IssueToken(user);

        var principal = tokens.ValidateToken(jwt);
        Assert.NotNull(principal);
        Assert.Equal(UserRoles.MaintenanceEngineer, principal!.FindFirst(ClaimTypes.Role)?.Value);

        // Tamper signature
        string tampered = jwt[..^2] + (jwt[^1] == 'a' ? "b" : "a");
        Assert.Null(tokens.ValidateToken(tampered));
    }

    [Fact]
    public void Persistence_FiltersAllFourAlertCategories_AndTimeRange()
    {
        var (_, repo) = OpenRepo();
        var t0 = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

        repo.InsertAlert(new AlertEntity(Guid.NewGuid(), "pump1", null, AlertCategories.Threshold, AlertSeverities.Warning, "thresh", 46, 45, t0));
        repo.InsertAlert(new AlertEntity(Guid.NewGuid(), "pump1", null, AlertCategories.DeepAnomaly, AlertSeverities.Warning, "deep", 0.9, null, t0.AddMinutes(1)));
        repo.InsertAlert(new AlertEntity(Guid.NewGuid(), "pump2", null, AlertCategories.FailureRisk, AlertSeverities.Critical, "risk", 0.95, null, t0.AddMinutes(2)));
        repo.InsertAlert(new AlertEntity(Guid.NewGuid(), "pump3", null, AlertCategories.SensorOffline, AlertSeverities.Warning, "lwt", null, null, t0.AddMinutes(3)));

        var all = repo.QueryAlertsFiltered();
        Assert.Equal(4, all.Count);
        Assert.Equal(AlertCategories.SensorOffline, all[0].Category); // newest first

        var onlyPump1 = repo.QueryAlertsFiltered(machineId: "pump1", category: AlertCategories.DeepAnomaly);
        Assert.Single(onlyPump1);
        Assert.Equal("deep", onlyPump1[0].Message);

        var ranged = repo.QueryAlertsFiltered(fromUtc: t0.AddMinutes(1), toUtc: t0.AddMinutes(2));
        Assert.Equal(2, ranged.Count);
    }

    [Fact]
    public void MqttSubscriber_ParsesLwtStatusPayload()
    {
        var lwt = MqttSubscriber.ParseStatusPayload(
            "factory/line1/pump3/status",
            """{"device_id":"pump3","status":"offline","source":"lwt","timestamp":"2026-12-28T10:00:00Z"}""");

        Assert.Equal("pump3", lwt.DeviceId);
        Assert.Equal("offline", lwt.Status);
        Assert.Equal("lwt", lwt.Source);
    }

    private sealed class StubBroadcaster : ILiveTelemetryBroadcaster
    {
        public List<MachineStatusEvent> Statuses { get; } = new();
        public List<AlertEvent> Alerts { get; } = new();

        public Task PublishTelemetryAsync(TelemetryEvent telemetry) => Task.CompletedTask;
        public Task PublishAlertAsync(AlertEvent alert) { Alerts.Add(alert); return Task.CompletedTask; }
        public Task PublishMachineStatusAsync(MachineStatusEvent status) { Statuses.Add(status); return Task.CompletedTask; }
    }

    private sealed class ToggleMlHandler : HttpMessageHandler
    {
        public bool Online { get; set; } = true;
        public int ScoreCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!Online)
                throw new HttpRequestException("ML service down");

            if (request.RequestUri!.AbsolutePath.EndsWith("/health", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

            ScoreCalls++;
            string json = """{"score":0.85,"is_anomaly":true,"model_version":"lstm-ae-v1"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task Pipeline_LwtOffline_ThresholdReload_AndMlOutageQueueDrain_WorkEndToEnd()
    {
        var (_, repo) = OpenRepo();
        var queries = new WindowQueryService();
        var broadcaster = new StubBroadcaster();
        var mlHandler = new ToggleMlHandler { Online = false };

        var pipeline = new TelemetryPipelineService(
            repo,
            queries,
            broadcaster,
            null,
            new PipelineOptions
            {
                MlWindowSize = 2,
                MlWindowStride = 1,
                MlRequestTimeout = TimeSpan.FromMilliseconds(500)
            },
            mlHandler);

        // 1. Delete pump1 vibration threshold -> no alert on high reading
        var vibSensor = repo.ListSensors("pump1").First(s => s.SensorType == "vibration");
        repo.DeleteThreshold(vibSensor.SensorId);
        pipeline.ReloadThresholdsFromDb();

        await pipeline.HandleTelemetryAsync(new TelemetryEvent("pump1", DateTime.UtcNow.AddSeconds(-10), 60.0, 38.0));
        Assert.Empty(repo.QueryAlertsFiltered(machineId: "pump1", category: AlertCategories.Threshold));

        // 2. Re-add threshold -> next reading fires persisted threshold alert even while ML is offline
        repo.UpsertThreshold(vibSensor.SensorId, 45.0, 55.0, 0);
        pipeline.ReloadThresholdsFromDb();

        await pipeline.HandleTelemetryAsync(new TelemetryEvent("pump1", DateTime.UtcNow.AddSeconds(-9), 60.0, 38.0));
        Assert.Single(repo.QueryAlertsFiltered(machineId: "pump1", category: AlertCategories.Threshold));

        // 3. ML was offline -> 0 predictions persisted, window queued in Circuit Breaker
        Assert.Empty(repo.RecentPredictions("pump1"));
        Assert.True(pipeline.CircuitBreaker.QueueDepth >= 1);

        // 4. LWT offline -> SENSOR.status = offline + SensorOffline alert persisted
        await pipeline.HandleStatusAsync("pump3", "offline", "lwt", DateTimeOffset.UtcNow);
        Assert.All(repo.ListSensors("pump3"), s => Assert.Equal("offline", s.Status));
        Assert.Single(repo.QueryAlertsFiltered(machineId: "pump3", category: AlertCategories.SensorOffline));

        // 5. ML recovers -> queue drains FIFO and persists delayed PREDICTION rows
        mlHandler.Online = true;
        await pipeline.CircuitBreaker.DrainQueuedWindowsAsync(async (req, resp) =>
        {
            await Task.CompletedTask;
            repo.InsertPrediction(req.DeviceId, req.Samples[0].Timestamp, req.Samples[^1].Timestamp,
                resp.AnomalyScore, resp.IsAnomaly, resp.ModelVersion);
        });
        Assert.NotEmpty(repo.RecentPredictions("pump1"));
    }
}
