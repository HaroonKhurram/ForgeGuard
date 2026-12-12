namespace SensorMonitor.Ingest.Ml;

public sealed class MlClientOptions
{
    /// <summary>Must end with '/'. Example: http://localhost:8000/</summary>
    public Uri BaseAddress { get; init; } = new("http://localhost:8000/");

    /// <summary>Timeout for each single attempt (plan default: 500 ms).</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Extra attempts after the first one. 0 = no retry.</summary>
    public int MaxRetries { get; init; } = 1;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(100);
}

public enum MlFailureKind
{
    Timeout,          // attempt took longer than RequestTimeout
    Unavailable,      // connection refused, DNS failure, network error
    ServerError,      // HTTP 5xx, 408 or 429
    ClientError,      // other HTTP 4xx (our request is wrong, retrying will not help)
    InvalidResponse   // 2xx but body is empty or not the expected JSON
}

public sealed class MlServiceException : Exception
{
    public MlFailureKind Kind { get; }
    public int? StatusCode { get; }

    public MlServiceException(MlFailureKind kind, string message,
                              int? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
        StatusCode = statusCode;
    }

    /// <summary>True if trying the same request again may succeed.</summary>
    public bool IsRetryable =>
        Kind is MlFailureKind.Timeout or MlFailureKind.Unavailable or MlFailureKind.ServerError;

    /// <summary>
    /// True if the circuit breaker (N8) should count this as a service failure.
    /// ClientError is our own bug, not an ML outage.
    /// </summary>
    public bool IsQualifyingFailure => Kind != MlFailureKind.ClientError;
}