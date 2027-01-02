namespace SensorMonitor.Core.Resilience;

public sealed record SensorSamplePoint(
    DateTimeOffset Timestamp,
    double Vibration,
    double Temperature);

public sealed record InferenceWindowRequest(
    string DeviceId,
    DateTimeOffset WindowTimestamp,
    IReadOnlyList<SensorSamplePoint> Samples);

public sealed record InferenceScoreResponse(
    double AnomalyScore,
    bool IsAnomaly,
    string ModelVersion,
    string? AnomalyType = null);

/// <summary>
/// Abstraction implemented by Mahnoor's N7 MlClient (and test doubles in N8).
/// </summary>
public interface IMlInferenceClient
{
    Task<InferenceScoreResponse> ScoreWindowAsync(
        InferenceWindowRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// Outcome returned to the fast-tier pipeline after evaluating a window through N8.
/// </summary>
public sealed record ProtectedInferenceResult(
    bool ScoredByMl,
    InferenceScoreResponse? MlResponse,
    bool UsedThresholdFallback,
    bool FallbackThresholdExceeded,
    bool QueuedForRetry,
    CircuitState CurrentState,
    bool IsMlServiceOnline);