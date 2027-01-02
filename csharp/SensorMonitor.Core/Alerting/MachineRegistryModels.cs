namespace SensorMonitor.Core.Alerting;

public enum MachineOperationalState
{
    Normal = 0,
    Warning = 1,
    Critical = 2,
    SensorOffline = 3
}

public enum AlertCategory
{
    Threshold = 0,
    DeepAnomaly = 1,
    FailureRisk = 2,
    SensorOffline = 3
}

public enum AlertSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2
}

public sealed record SensorThresholdConfig(
    string MachineId,
    string SensorType,
    double WarningLimit,
    double CriticalLimit,
    TimeSpan CooldownDuration);

public sealed record MachineRecord(
    string MachineId,
    string DisplayName,
    string LineName,
    MachineOperationalState Status,
    DateTimeOffset LastSeenUtc,
    double? LatestVibration = null,
    double? LatestTemperature = null);

public sealed record AlertEvent(
    Guid AlertId,
    string MachineId,
    string SensorType,
    AlertCategory Category,
    AlertSeverity Severity,
    string Message,
    double? ObservedValue,
    double? ThresholdValue,
    DateTimeOffset CreatedAtUtc);

public sealed record MachineStatusChangeEvent(
    string MachineId,
    MachineOperationalState PreviousStatus,
    MachineOperationalState CurrentStatus,
    DateTimeOffset TimestampUtc);