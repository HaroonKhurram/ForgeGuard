namespace SensorMonitor.Core.Resilience;

/// <summary>
/// Three-state Circuit Breaker states (Task N8).
/// </summary>
public enum CircuitState
{
    Closed = 0,   // Normal: inference windows are sent to the Python ML service
    Open = 1,     // Tripped: calls fail fast; windows buffer in bounded queue & threshold fallback runs
    HalfOpen = 2  // Probing: controlled probe tests if the ML service has recovered
}

/// <summary>
/// Policy applied when the bounded inference retry queue reaches capacity.
/// </summary>
public enum QueueOverflowPolicy
{
    DropOldest = 0, // Recommended default: discard oldest stale window, retain newest
    RejectNewest = 1
}

/// <summary>
/// Configurable thresholds, timeouts, queue bounds, TTL, and drain pacing for N8.
/// </summary>
public sealed record CircuitBreakerOptions
{
    public int FailureThreshold { get; init; } = 3;
    public TimeSpan CooldownDuration { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan PerRequestTimeout { get; init; } = TimeSpan.FromMilliseconds(500);

    public int MaxQueueCapacity { get; init; } = 100;
    public QueueOverflowPolicy OverflowPolicy { get; init; } = QueueOverflowPolicy.DropOldest;
    public TimeSpan MaxWindowAge { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan DrainInterval { get; init; } = TimeSpan.FromMilliseconds(100);
    public int MaxDrainRetries { get; init; } = 2;
}