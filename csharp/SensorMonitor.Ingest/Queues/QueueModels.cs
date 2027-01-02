namespace SensorMonitor.Ingest.Queues;

public enum OverflowPolicy
{
    /// <summary>Queue full: remove the oldest item to make room for the new one.</summary>
    DropOldest,

    /// <summary>Queue full: refuse the new item (TryEnqueue returns false).</summary>
    Reject
}

public enum AlertType
{
    ThresholdBreach,
    SilentSensor,
    Anomaly
}

// Minimal alert shape. If D7/D10 already define their own Alert type,
// use that one instead and delete this record (keep a single Alert type).
public sealed record Alert(string DeviceId, DateTime TimeUtc, AlertType Type, string Message);