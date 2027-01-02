using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using SensorMonitor.Core.Alerting;
using SensorMonitor.Persistence;
using SensorMonitor.Web.Auth;
using SensorMonitor.Web.Hubs;
using SensorMonitor.Web.Models;
using SensorMonitor.Web.Services;

var builder = WebApplication.CreateBuilder(args);

string dbPath = Environment.GetEnvironmentVariable("FORGEGUARD_DB_PATH")
    ?? builder.Configuration.GetConnectionString("ForgeGuard")
    ?? Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", "data", "forgeguard.db"));

string internalIngestKey = Environment.GetEnvironmentVariable("INTERNAL_INGEST_KEY")
    ?? "forgeguard-local-ingest-key";

builder.Services.AddSingleton(new ForgeGuardDatabase(dbPath));
builder.Services.AddSingleton<ForgeGuardRepository>();
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddSingleton<ILiveTelemetryBroadcaster, LiveTelemetryBroadcaster>();
builder.Services.AddSingleton<IWindowQueryService, WindowQueryService>();
builder.Services.AddSingleton<TelemetryPipelineService>();
builder.Services.AddHostedService<PipelineHealthProbeWorker>();

builder.Services
    .AddAuthentication(JwtTokenService.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, BearerJwtAuthenticationHandler>(JwtTokenService.SchemeName, _ => { });
builder.Services.AddAuthorization();
builder.Services.AddSignalR();

builder.Services.AddCors(options =>
{
    options.AddPolicy("DashboardCors", policy =>
    {
        policy
            .SetIsOriginAllowed(_ => true)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

var app = builder.Build();

// Initialize SQLite schema & seed defaults + demo accounts idempotently
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ForgeGuardDatabase>();
    db.Migrate();
    var repo = scope.ServiceProvider.GetRequiredService<ForgeGuardRepository>();
    ForgeGuardSeeder.SeedDefaults(repo);
    ForgeGuardSeeder.SeedDemoUsers(repo);
    scope.ServiceProvider.GetRequiredService<TelemetryPipelineService>().ReloadThresholdsFromDb();
}

app.UseCors("DashboardCors");
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

// ---------- Public Health & Auth (FR-01) ----------

app.MapGet("/api/health", () => Results.Ok(new
{
    service = "SensorMonitor.Web",
    status = "running",
    timestamp = DateTime.UtcNow
}));

app.MapPost("/api/auth/login", (LoginRequest req, ForgeGuardRepository repo, JwtTokenService tokens) =>
{
    if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password))
        return Results.Json(new { error = "Invalid email or password." }, statusCode: 401);

    var user = repo.Authenticate(req.Email.Trim(), req.Password);
    if (user is null)
        return Results.Json(new { error = "Invalid email or password." }, statusCode: 401);

    string token = tokens.IssueToken(user);
    return Results.Ok(new
    {
        token,
        user = new
        {
            userId = user.UserId,
            name = user.DisplayName,
            email = user.Username,
            role = user.Role
        }
    });
});

app.MapPost("/api/auth/logout", () => Results.Ok(new { status = "logged_out" }))
   .RequireAuthorization();

app.MapGet("/api/auth/me", (ClaimsPrincipal user) => Results.Ok(new
{
    userId = user.FindFirstValue(ClaimTypes.NameIdentifier),
    name = user.FindFirstValue(ClaimTypes.Name),
    email = user.FindFirstValue(ClaimTypes.Email),
    role = user.FindFirstValue(ClaimTypes.Role)
})).RequireAuthorization();

// ---------- Internal Ingest Endpoints (from SensorMonitor.Ingest) ----------

bool IsAuthorizedInternal(HttpRequest request)
{
    if (!request.Headers.TryGetValue("X-ForgeGuard-Internal-Key", out var provided))
        return false;
    byte[] a = Encoding.UTF8.GetBytes(provided.ToString());
    byte[] b = Encoding.UTF8.GetBytes(internalIngestKey);
    return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
}

app.MapPost("/api/internal/telemetry", async (
    HttpRequest request,
    TelemetryEvent telemetry,
    TelemetryPipelineService pipeline) =>
{
    if (!IsAuthorizedInternal(request))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(telemetry.DeviceId))
        return Results.BadRequest(new { error = "device_id is required." });

    await pipeline.HandleTelemetryAsync(telemetry);
    return Results.Accepted();
});

app.MapPost("/api/internal/status", async (
    HttpRequest request,
    InternalStatusRequest status,
    TelemetryPipelineService pipeline) =>
{
    if (!IsAuthorizedInternal(request))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(status.DeviceId) || string.IsNullOrWhiteSpace(status.Status))
        return Results.BadRequest(new { error = "device_id and status are required." });

    await pipeline.HandleStatusAsync(
        status.DeviceId,
        status.Status,
        status.Source ?? "lwt",
        status.Timestamp ?? DateTimeOffset.UtcNow);
    return Results.Accepted();
});

// ---------- Shared Dashboard Snapshot (Operator & Maintenance Engineer) ----------

app.MapGet("/api/machines", (ForgeGuardRepository repo) => Results.Ok(repo.ListMachines()))
   .RequireAuthorization();

app.MapGet("/api/dashboard/snapshot", (TelemetryPipelineService pipeline) =>
    Results.Ok(new
    {
        mlServiceOnline = pipeline.IsMlOnline,
        circuitState = pipeline.CircuitBreaker.State.ToString(),
        queueDepth = pipeline.CircuitBreaker.QueueDepth,
        machines = pipeline.GetDashboardSnapshot()
    }))
   .RequireAuthorization(p => p.RequireRole(UserRoles.Operator, UserRoles.MaintenanceEngineer));

app.MapGet("/api/series", (
    string? machine,
    string? sensor,
    int? seconds,
    int? maxPoints,
    IWindowQueryService queries) =>
{
    var name = WindowQueryService.NormalizeSensor(sensor);
    if (string.IsNullOrWhiteSpace(machine) || name is null)
        return Results.BadRequest(new { error = "machine and a valid sensor are required." });
    if (seconds is null or < 1 or > 86400)
        return Results.BadRequest(new { error = "seconds must be between 1 and 86400." });

    return Results.Ok(queries.Series(machine, name, seconds.Value, Math.Clamp(maxPoints ?? 400, 2, 2000)));
}).RequireAuthorization(p => p.RequireRole(UserRoles.Operator, UserRoles.MaintenanceEngineer));

// ---------- Operator-Only Window Queries & Live Alerts (Fig. 4.5, FR-04) ----------

app.MapGet("/api/query/window", (
    string? machine,
    string? sensor,
    int? seconds,
    IWindowQueryService queries) =>
{
    var name = WindowQueryService.NormalizeSensor(sensor);
    if (string.IsNullOrWhiteSpace(machine) || name is null)
        return Results.BadRequest(new { error = "machine and a valid sensor are required." });
    if (seconds is null or < 1 or > 86400)
        return Results.BadRequest(new { error = "seconds must be between 1 and 86400." });

    var result = queries.QueryLast(machine, name, seconds.Value);
    return result is null
        ? Results.NotFound(new { error = "No data yet for this machine and sensor." })
        : Results.Ok(result);
}).RequireAuthorization(p => p.RequireRole(UserRoles.Operator));

app.MapGet("/api/machines/{machineId}/stats", (
    string machineId,
    string? sensor,
    int? minutes,
    IWindowQueryService queries) =>
{
    var name = WindowQueryService.NormalizeSensor(sensor);
    if (name is null)
        return Results.BadRequest(new { error = "sensor must be vibration or temperature." });
    if (minutes is null or < 1 or > 60)
        return Results.BadRequest(new { error = "minutes must be between 1 and 60." });

    var result = queries.QueryLast(machineId, name, minutes.Value * 60);
    return result is null
        ? Results.Ok(new { count = 0 })
        : Results.Ok(new { count = result.Count, min = result.Min, max = result.Max, sum = result.Sum, toUtc = result.ToUtc });
}).RequireAuthorization(p => p.RequireRole(UserRoles.Operator));

app.MapGet("/api/alerts/live", (TelemetryPipelineService pipeline) =>
    Results.Ok(pipeline.LiveAlerts.Query().Take(50).Select(a => new
    {
        alertId = a.AlertId,
        machineId = a.MachineId,
        sensorType = a.SensorType,
        category = a.Category.ToString(),
        severity = a.Severity.ToString(),
        message = a.Message,
        createdAtUtc = a.CreatedAtUtc
    })))
   .RequireAuthorization(p => p.RequireRole(UserRoles.Operator));

// ---------- Maintenance Engineer-Only Alert History & Predictions (Fig. 4.5, FR-09) ----------

app.MapGet("/api/alerts", (
    string? machine,
    string? alertType,
    DateTimeOffset? fromUtc,
    DateTimeOffset? toUtc,
    ForgeGuardRepository repo) =>
{
    try
    {
        string? category = NormalizeAlertCategory(alertType);
        var rows = repo.QueryAlertsFiltered(
            string.IsNullOrWhiteSpace(machine) ? null : machine.Trim(),
            category,
            fromUtc,
            toUtc,
            limit: 200);
        return Results.Ok(rows);
    }
    catch (Exception ex) when (ForgeGuardDatabase.IsDatabaseUnavailable(ex))
    {
        return Results.Json(new { error = "Alert database is currently unavailable." }, statusCode: 503);
    }
}).RequireAuthorization(p => p.RequireRole(UserRoles.MaintenanceEngineer));

app.MapGet("/api/predictions", (string? machine, ForgeGuardRepository repo) =>
{
    try
    {
        return Results.Ok(repo.RecentPredictionsAll(string.IsNullOrWhiteSpace(machine) ? null : machine.Trim(), 100));
    }
    catch (Exception ex) when (ForgeGuardDatabase.IsDatabaseUnavailable(ex))
    {
        return Results.Json(new { error = "Prediction database is currently unavailable." }, statusCode: 503);
    }
}).RequireAuthorization(p => p.RequireRole(UserRoles.MaintenanceEngineer));

// ---------- Admin-Only User & Threshold Management (Fig. 4.5, FR-01, FR-05) ----------

app.MapGet("/api/users", (ForgeGuardRepository repo) =>
    Results.Ok(repo.ListUsers().Select(u => new
    {
        userId = u.UserId,
        name = u.DisplayName,
        email = u.Username,
        role = u.Role,
        createdAtUtc = u.CreatedAtUtc
    })))
   .RequireAuthorization(p => p.RequireRole(UserRoles.Admin));

app.MapPost("/api/users", (CreateUserRequest req, ForgeGuardRepository repo) =>
{
    if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Name) ||
        string.IsNullOrWhiteSpace(req.Password) || !UserRoles.All.Contains(req.Role))
    {
        return Results.BadRequest(new { error = "Valid name, email, password, and role (Operator, Maintenance Engineer, Admin) are required." });
    }
    if (repo.GetUser(req.Email.Trim()) is not null)
        return Results.Conflict(new { error = "A user with that email already exists." });

    long id = repo.CreateUser(req.Email.Trim(), req.Name.Trim(), req.Role, req.Password);
    return Results.Created($"/api/users/{id}", new { userId = id, name = req.Name.Trim(), email = req.Email.Trim(), role = req.Role });
}).RequireAuthorization(p => p.RequireRole(UserRoles.Admin));

app.MapPut("/api/users/{userId:long}", (long userId, UpdateUserRequest req, ForgeGuardRepository repo) =>
{
    if (string.IsNullOrWhiteSpace(req.Name) || !UserRoles.All.Contains(req.Role))
        return Results.BadRequest(new { error = "Valid name and role are required." });

    var existing = repo.GetUserById(userId);
    if (existing is null)
        return Results.NotFound(new { error = "User not found." });

    if (existing.Role == UserRoles.Admin && req.Role != UserRoles.Admin &&
        repo.ListUsers().Count(u => u.Role == UserRoles.Admin) <= 1)
    {
        return Results.BadRequest(new { error = "Cannot demote the last remaining Admin." });
    }

    repo.UpdateUser(userId, req.Name.Trim(), req.Role, req.Password);
    return Results.Ok(new { userId, name = req.Name.Trim(), email = existing.Username, role = req.Role });
}).RequireAuthorization(p => p.RequireRole(UserRoles.Admin));

app.MapDelete("/api/users/{userId:long}", (long userId, ClaimsPrincipal caller, ForgeGuardRepository repo) =>
{
    if (long.TryParse(caller.FindFirstValue(ClaimTypes.NameIdentifier), out long callerId) && callerId == userId)
        return Results.BadRequest(new { error = "Cannot delete your own active Admin account." });

    var target = repo.GetUserById(userId);
    if (target is null)
        return Results.NotFound(new { error = "User not found." });

    if (target.Role == UserRoles.Admin && repo.ListUsers().Count(u => u.Role == UserRoles.Admin) <= 1)
        return Results.BadRequest(new { error = "Cannot delete the last remaining Admin." });

    repo.DeleteUser(userId);
    return Results.NoContent();
}).RequireAuthorization(p => p.RequireRole(UserRoles.Admin));

app.MapGet("/api/sensors", (ForgeGuardRepository repo) => Results.Ok(repo.ListSensors()))
   .RequireAuthorization(p => p.RequireRole(UserRoles.Admin));

app.MapGet("/api/thresholds", (ForgeGuardRepository repo) => Results.Ok(repo.ListThresholdsWithSensors()))
   .RequireAuthorization(p => p.RequireRole(UserRoles.Admin));

app.MapPut("/api/thresholds/{sensorId:long}", (
    long sensorId,
    UpsertThresholdRequest req,
    ForgeGuardRepository repo,
    TelemetryPipelineService pipeline) =>
{
    if (req.WarningLimit < 0 || req.CriticalLimit < req.WarningLimit || req.CooldownSeconds < 0)
        return Results.BadRequest(new { error = "Threshold limits must be >= 0 and criticalLimit >= warningLimit." });

    repo.UpsertThreshold(sensorId, req.WarningLimit, req.CriticalLimit, req.CooldownSeconds);
    pipeline.ReloadThresholdsFromDb();
    return Results.Ok(repo.GetThreshold(sensorId));
}).RequireAuthorization(p => p.RequireRole(UserRoles.Admin));

app.MapDelete("/api/thresholds/{sensorId:long}", (
    long sensorId,
    ForgeGuardRepository repo,
    TelemetryPipelineService pipeline) =>
{
    repo.DeleteThreshold(sensorId);
    pipeline.ReloadThresholdsFromDb();
    return Results.NoContent();
}).RequireAuthorization(p => p.RequireRole(UserRoles.Admin));

// ---------- Plant & Fault Controls (Live LWT Disconnect/Reconnect & ML Toggle) ----------

string simControlBase = (Environment.GetEnvironmentVariable("SIM_CONTROL_URL") ?? "http://127.0.0.1:8090").TrimEnd('/');

app.MapGet("/api/control/state", (TelemetryPipelineService pipeline) =>
    Results.Ok(new
    {
        mlForcedOffline = pipeline.IsMlForcedOffline,
        mlServiceOnline = pipeline.IsMlOnline,
        circuitState = pipeline.CircuitBreaker.State.ToString(),
        queueDepth = pipeline.CircuitBreaker.QueueDepth
    }))
   .RequireAuthorization(p => p.RequireRole(UserRoles.Operator));

app.MapPost("/api/control/ml", (MlToggleRequest req, TelemetryPipelineService pipeline) =>
{
    pipeline.SetMlForcedOffline(!req.Enabled);
    return Results.Ok(new
    {
        mlForcedOffline = pipeline.IsMlForcedOffline,
        mlServiceOnline = pipeline.IsMlOnline,
        circuitState = pipeline.CircuitBreaker.State.ToString(),
        queueDepth = pipeline.CircuitBreaker.QueueDepth
    });
}).RequireAuthorization(p => p.RequireRole(UserRoles.Operator));

app.MapPost("/api/control/pumps/{machineId}/{action}", async (
    string machineId,
    string action,
    CancellationToken ct) =>
{
    string m = machineId.Trim().ToLowerInvariant();
    string act = action.Trim().ToLowerInvariant();
    if (m is not ("pump1" or "pump2" or "pump3"))
        return Results.BadRequest(new { error = "Unknown machineId. Use pump1, pump2, or pump3." });
    if (act is not ("disconnect" or "reconnect"))
        return Results.BadRequest(new { error = "Action must be disconnect or reconnect." });

    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        using var res = await http.PostAsync($"{simControlBase}/pumps/{m}/{act}", null, ct);
        string body = await res.Content.ReadAsStringAsync(ct);
        return res.IsSuccessStatusCode
            ? Results.Content(body, "application/json")
            : Results.Json(new { error = $"Simulator control returned {(int)res.StatusCode}: {body}" }, statusCode: 502);
    }
    catch (Exception ex)
    {
        return Results.Json(
            new { error = $"Simulator control server is not reachable at {simControlBase}: {ex.Message}" },
            statusCode: 503);
    }
}).RequireAuthorization(p => p.RequireRole(UserRoles.Operator));

// SignalR WebSocket hub (authenticated: Operator & Maintenance Engineer)
app.MapHub<TelemetryHub>("/hubs/telemetry");

app.Run();

static string? NormalizeAlertCategory(string? alertType)
{
    if (string.IsNullOrWhiteSpace(alertType)) return null;
    return alertType.Trim().ToLowerInvariant() switch
    {
        "threshold" => AlertCategories.Threshold,
        "deep anomaly" or "deepanomaly" => AlertCategories.DeepAnomaly,
        "failure risk" or "failurerisk" => AlertCategories.FailureRisk,
        "sensor offline" or "sensoroffline" => AlertCategories.SensorOffline,
        _ => alertType.Trim()
    };
}

public sealed record LoginRequest(string Email, string Password);
public sealed record InternalStatusRequest(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("source")] string? Source,
    [property: JsonPropertyName("timestamp")] DateTimeOffset? Timestamp);
public sealed record CreateUserRequest(string Name, string Email, string Role, string Password);
public sealed record UpdateUserRequest(string Name, string Role, string? Password);
public sealed record UpsertThresholdRequest(double WarningLimit, double CriticalLimit, int CooldownSeconds);
public sealed record MlToggleRequest(bool Enabled);

public partial class Program { }
