namespace SensorMonitor.Persistence;

// D11 persistence records. Enum-like fields are stored as text so the database
// stays readable and matches D10's MachineOperationalState / AlertCategory /
// AlertSeverity names exactly (see README "Mapping to D10 / D7").

public static class UserRoles
{
    public const string Admin = "Admin";
    public const string Operator = "Operator";
    public const string MaintenanceEngineer = "Maintenance Engineer";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Admin,
        Operator,
        MaintenanceEngineer
    };
}

public static class MachineStatuses
{
    public const string Normal = "Normal";
    public const string Warning = "Warning";
    public const string Critical = "Critical";
    public const string SensorOffline = "SensorOffline";
}

public static class AlertCategories
{
    public const string Threshold = "Threshold";
    public const string DeepAnomaly = "DeepAnomaly";
    public const string FailureRisk = "FailureRisk";
    public const string SensorOffline = "SensorOffline";
}

public static class AlertSeverities
{
    public const string Info = "Info";
    public const string Warning = "Warning";
    public const string Critical = "Critical";
}

public sealed record AppUserRecord(
    long UserId,
    string Username,
    string DisplayName,
    string Role,
    string PasswordHash,
    DateTimeOffset CreatedAtUtc);

public sealed record MachineEntity(
    string MachineId,
    string DisplayName,
    string LineName,
    string Status,
    DateTimeOffset? LastSeenUtc);

public sealed record SensorEntity(
    long SensorId,
    string MachineId,
    string SensorType,
    string Unit,
    string MqttTopic = "",
    string Status = "online");

public sealed record ThresholdView(
    long ThresholdId,
    long SensorId,
    string MachineId,
    string SensorType,
    string Unit,
    string MqttTopic,
    string Status,
    double WarningLimit,
    double CriticalLimit,
    int CooldownSeconds,
    DateTimeOffset UpdatedAtUtc);

public sealed record ThresholdEntity(
    long ThresholdId,
    long SensorId,
    double WarningLimit,
    double CriticalLimit,
    int CooldownSeconds,
    DateTimeOffset UpdatedAtUtc);

public sealed record AlertEntity(
    Guid AlertId,
    string MachineId,
    long? SensorId,
    string Category,
    string Severity,
    string Message,
    double? ObservedValue,
    double? ThresholdValue,
    DateTimeOffset CreatedAtUtc,
    long? AcknowledgedByUserId = null,
    DateTimeOffset? AcknowledgedAtUtc = null);

public sealed record PredictionEntity(
    long PredictionId,
    string MachineId,
    DateTimeOffset WindowStartUtc,
    DateTimeOffset WindowEndUtc,
    double Score,
    bool IsAnomaly,
    string ModelVersion,
    DateTimeOffset CreatedAtUtc,
    string RiskLevel = "Normal");

/// <summary>Row counts per table, used by the restart demo and tests.</summary>
public sealed record TableCounts(
    long Users, long Machines, long Sensors, long Thresholds, long Alerts, long Predictions);
