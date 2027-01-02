using SensorMonitor.Web.Hubs;
using SensorMonitor.Web.Models;
using SensorMonitor.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// Register SignalR real-time hub services and our live event broadcaster
builder.Services.AddSignalR();
builder.Services.AddSingleton<ILiveTelemetryBroadcaster, LiveTelemetryBroadcaster>();
builder.Services.AddSingleton<IWindowQueryService, WindowQueryService>(); // D9

// Allow local browser dashboards (e.g., React on localhost:5173 or localhost:3000) to connect to SignalR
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

app.UseCors("DashboardCors");
app.UseDefaultFiles();
app.UseStaticFiles();

// Health check endpoint
app.MapGet("/api/health", () => Results.Ok(new
{
    service = "SensorMonitor.Web",
    hub = "/hubs/telemetry",
    status = "running",
    timestamp = DateTime.UtcNow
}));


// D9: points for the live time-series chart.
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
});

// D9: Max/Min/Sum/Average over the last N seconds of data (binary search + Segment Tree).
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
});
// Internal push endpoints: SensorMonitor.Ingest (or a test script) posts validated events here
// to broadcast them live over SignalR to all connected browsers.
app.MapPost("/api/live/telemetry", async (
    TelemetryEvent telemetry,
    ILiveTelemetryBroadcaster broadcaster,
    IWindowQueryService queries) =>
{
    if (string.IsNullOrWhiteSpace(telemetry.DeviceId))
        return Results.BadRequest(new { error = "device_id is required." });

    queries.Ingest(telemetry); // D9: keep the reading for window queries
    await broadcaster.PublishTelemetryAsync(telemetry);
    return Results.Accepted();
});

app.MapPost("/api/live/alerts", async (
    AlertEvent alert,
    ILiveTelemetryBroadcaster broadcaster) =>
{
    if (string.IsNullOrWhiteSpace(alert.DeviceId) || string.IsNullOrWhiteSpace(alert.Message))
        return Results.BadRequest(new { error = "device_id and message are required." });

    await broadcaster.PublishAlertAsync(alert);
    return Results.Accepted();
});

app.MapPost("/api/live/status", async (
    MachineStatusEvent status,
    ILiveTelemetryBroadcaster broadcaster) =>
{
    if (string.IsNullOrWhiteSpace(status.DeviceId) || string.IsNullOrWhiteSpace(status.Status))
        return Results.BadRequest(new { error = "device_id and status are required." });

    await broadcaster.PublishMachineStatusAsync(status);
    return Results.Accepted();
});

// M5: window statistics for the 3D viewer, answered by the Segment Tree (D9 service).
// The window ends at the newest stored reading, not at the current clock time.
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
});

// Mount the SignalR WebSocket hub at /hubs/telemetry
app.MapHub<TelemetryHub>("/hubs/telemetry");

app.Run();

// Exposed for automated integration testing
public partial class Program { }