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

// Mount the SignalR WebSocket hub at /hubs/telemetry
app.MapHub<TelemetryHub>("/hubs/telemetry");

app.Run();

// Exposed for automated integration testing
public partial class Program { }