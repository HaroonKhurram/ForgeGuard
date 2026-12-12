using System.Text.Json.Serialization;

namespace SensorMonitor.Ingest.Ml;

public sealed record WindowPoint(
    [property: JsonPropertyName("time")] string Time,
    [property: JsonPropertyName("vibration")] double Vibration,
    [property: JsonPropertyName("temp")] double Temp);

public sealed record ScoreRequest(
    [property: JsonPropertyName("device_id")] string DeviceId,
    [property: JsonPropertyName("window")] IReadOnlyList<WindowPoint> Window);

public sealed record ScoreResponse(
    [property: JsonPropertyName("score")] double Score,
    [property: JsonPropertyName("is_anomaly")] bool IsAnomaly,
    [property: JsonPropertyName("model_version")] string? ModelVersion);