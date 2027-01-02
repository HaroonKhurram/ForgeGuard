using Microsoft.AspNetCore.SignalR;
using SensorMonitor.Web.Hubs;
using SensorMonitor.Web.Models;

namespace SensorMonitor.Web.Services;

/// <summary>
/// Server-side contract for pushing real-time events to connected dashboard clients.
/// </summary>
public interface ILiveTelemetryBroadcaster
{
    Task PublishTelemetryAsync(TelemetryEvent telemetry);
    Task PublishAlertAsync(AlertEvent alert);
    Task PublishMachineStatusAsync(MachineStatusEvent status);
}

/// <summary>
/// Wraps SignalR's IHubContext so any backend service or HTTP endpoint
/// can broadcast live events without coupling directly to hub internals.
/// </summary>
public sealed class LiveTelemetryBroadcaster : ILiveTelemetryBroadcaster
{
    private readonly IHubContext<TelemetryHub, ITelemetryClient> _hubContext;
    private readonly ILogger<LiveTelemetryBroadcaster> _logger;

    public LiveTelemetryBroadcaster(
        IHubContext<TelemetryHub, ITelemetryClient> hubContext,
        ILogger<LiveTelemetryBroadcaster> logger)
    {
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task PublishTelemetryAsync(TelemetryEvent telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        await _hubContext.Clients.All.TelemetryReceived(telemetry);
    }

    public async Task PublishAlertAsync(AlertEvent alert)
    {
        ArgumentNullException.ThrowIfNull(alert);
        _logger.LogInformation(
            "Broadcasting {AlertType} alert for {DeviceId}: {Message}",
            alert.AlertType,
            alert.DeviceId,
            alert.Message);

        await _hubContext.Clients.All.AlertRaised(alert);
    }

    public async Task PublishMachineStatusAsync(MachineStatusEvent status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _logger.LogInformation(
            "Broadcasting machine status change for {DeviceId} -> {Status}",
            status.DeviceId,
            status.Status);

        await _hubContext.Clients.All.MachineStatusChanged(status);
    }
}