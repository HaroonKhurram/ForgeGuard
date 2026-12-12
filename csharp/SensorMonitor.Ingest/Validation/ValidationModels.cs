namespace SensorMonitor.Ingest.Validation;

public enum ValidationError
{
    MalformedJson,
    MissingField,
    WrongFieldType,
    UnknownDevice,
    TopicMismatch,
    BadTimestamp,
    FutureTimestamp,
    StaleTimestamp,
    OutOfRange,
    Duplicate
}

public record ValidationResult(
    bool IsValid,
    IReadOnlyList<ValidationError> Errors,
    Reading? Reading)
{
    public static ValidationResult Ok(Reading reading) =>
        new(true, Array.Empty<ValidationError>(), reading);
}

public class ValidationOptions
{
    public IReadOnlySet<string> KnownDevices { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pump1", "pump2", "pump3"
        };

    public double MinVibration { get; init; } = 0;
    public double MaxVibration { get; init; } = 100;

    public double MinTemp { get; init; } = -20;
    public double MaxTemp { get; init; } = 150;

    public TimeSpan MaxFutureSkew { get; init; } =
        TimeSpan.FromSeconds(30);

    public TimeSpan? MaxAge { get; init; } = null;

    public int DuplicateHistoryPerDevice { get; init; } = 1000;
}
