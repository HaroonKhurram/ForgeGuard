using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SensorMonitor.Web.Models;

namespace SensorMonitor.Web.Hubs;

/// <summary>
/// Strongly-typed client methods that connected browsers listen for over SignalR.
/// Event names match the documented N9 contract:
/// - TelemetryReceived
/// - AlertRaised
/// - MachineStatusChanged
/// </summary>
public interface ITelemetryClient
{
    Task TelemetryReceived(TelemetryEvent telemetry);
    Task AlertRaised(AlertEvent alert);
    Task MachineStatusChanged(MachineStatusEvent status);
}

/// <summary>
/// Real-time SignalR hub mounted at /hubs/telemetry.
/// Broadcasts live readings, alerts, and machine state changes to browser clients.
/// </summary>
[Authorize(Roles = "Operator,Maintenance Engineer")]
public sealed class TelemetryHub : Hub<ITelemetryClient>
{
    private readonly ILogger<TelemetryHub> _logger;

    public TelemetryHub(ILogger<TelemetryHub> logger)
    {
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        _logger.LogInformation("Dashboard client connected: {ConnectionId}", Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogInformation("Dashboard client disconnected: {ConnectionId}", Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Allows a browser client to subscribe to updates for one specific machine (e.g. "pump1").
    /// </summary>
    public async Task SubscribeToMachine(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return;

        string groupName = deviceId.Trim().ToLowerInvariant();
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
    }

    /// <summary>
    /// Allows a browser client to stop receiving machine-specific updates for one machine.
    /// </summary>
    public async Task UnsubscribeFromMachine(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return;

        string groupName = deviceId.Trim().ToLowerInvariant();
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
    }
}