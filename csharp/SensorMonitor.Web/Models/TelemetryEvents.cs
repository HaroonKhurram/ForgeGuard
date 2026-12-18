using System.Text.Json.Serialization;

namespace SensorMonitor.Web.Models;

/// <summary>
/// Pushed to browsers whenever a validated sensor reading arrives ("TelemetryReceived").
/// Matches the JSON field naming in docs/contracts.md.
/// </summary>
public sealed record TelemetryEvent(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("time")] DateTime Time,
    [property: JsonPropertyName("vibration")] double Vibration,
    [property: JsonPropertyName("temp")] double Temp);

/// <summary>
/// Pushed to browsers whenever a threshold, deep anomaly, failure risk, or offline alert fires ("AlertRaised").
/// </summary>
public sealed record AlertEvent(
    [property: JsonPropertyName("alert_id")] string AlertId,
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("sensor_type")] string SensorType,
    [property: JsonPropertyName("alert_type")] string AlertType,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("created_at")] DateTime CreatedAt);

/// <summary>
/// Pushed to browsers when a machine changes state ("MachineStatusChanged"):
/// Normal, Warning, Critical, or SensorOffline (SRS Section 4.7).
/// </summary>
public sealed record MachineStatusEvent(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("anomaly_score")] double? AnomalyScore,
    [property: JsonPropertyName("ml_service_online")] bool MlServiceOnline,
    [property: JsonPropertyName("updated_at")] DateTime UpdatedAt);