
using System.Globalization;
using System.Text.Json;

namespace SensorMonitor.Ingest.Validation;

public sealed class MessageValidator
{
    private readonly ValidationOptions _options;
    private readonly object _sync = new();

    private readonly RejectionCounter _rejectionCounter = new();

    public RejectionCounter Rejections => _rejectionCounter;

    private readonly Dictionary<string, (Queue<DateTime> Queue, HashSet<DateTime> Seen)>
        _seenTimestamps = new(StringComparer.OrdinalIgnoreCase);

    public MessageValidator(ValidationOptions? options = null)
    {
        _options = options ?? new ValidationOptions();
    }

    public ValidationResult Validate(
        string topic,
        string payload,
        DateTime? nowUtc = null)
    {
        var errors = new List<ValidationError>();

        if (!topic.StartsWith("factory/line1/") ||
            !topic.EndsWith("/telemetry"))
        {
            return Invalid(ValidationError.TopicMismatch);
        }

        string topicDevice =
            topic["factory/line1/".Length..^"/telemetry".Length];

        if (string.IsNullOrWhiteSpace(topicDevice) ||
            topicDevice.Contains('/'))
        {
            return Invalid(ValidationError.TopicMismatch);
        }

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            return Invalid(ValidationError.MalformedJson);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return Invalid(ValidationError.WrongFieldType);

            var root = document.RootElement;

            string? deviceId = null;
            string? timeText = null;
            double vibration = 0;
            double temp = 0;

            if (!root.TryGetProperty("device_id", out var device))
                errors.Add(ValidationError.MissingField);
            else if (device.ValueKind != JsonValueKind.String)
                errors.Add(ValidationError.WrongFieldType);
            else
                deviceId = device.GetString();

            if (!root.TryGetProperty("time", out var time))
                errors.Add(ValidationError.MissingField);
            else if (time.ValueKind != JsonValueKind.String)
                errors.Add(ValidationError.WrongFieldType);
            else
                timeText = time.GetString();

            if (!root.TryGetProperty("vibration", out var vibrationValue))
                errors.Add(ValidationError.MissingField);
            else if (vibrationValue.ValueKind != JsonValueKind.Number ||
                     !vibrationValue.TryGetDouble(out vibration))
                errors.Add(ValidationError.WrongFieldType);

            if (!root.TryGetProperty("temp", out var tempValue))
                errors.Add(ValidationError.MissingField);
            else if (tempValue.ValueKind != JsonValueKind.Number ||
                     !tempValue.TryGetDouble(out temp))
                errors.Add(ValidationError.WrongFieldType);

            if (errors.Count > 0)
                return Reject(errors);

            if (string.IsNullOrWhiteSpace(deviceId) ||
                !_options.KnownDevices.Contains(deviceId))
                errors.Add(ValidationError.UnknownDevice);

            if (!string.Equals(deviceId, topicDevice, StringComparison.Ordinal))
                errors.Add(ValidationError.TopicMismatch);

            if (!DateTimeOffset.TryParseExact(
                    timeText,
                    "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal |
                    DateTimeStyles.AdjustToUniversal,
                    out var timestamp))
                errors.Add(ValidationError.BadTimestamp);

            if (errors.Contains(ValidationError.BadTimestamp))
                return Reject(errors);

            var now = nowUtc ?? DateTime.UtcNow;
            now = DateTime.SpecifyKind(now, DateTimeKind.Utc);

            if (timestamp.UtcDateTime > now + _options.MaxFutureSkew)
                errors.Add(ValidationError.FutureTimestamp);

            if (_options.MaxAge.HasValue &&
                timestamp.UtcDateTime < now - _options.MaxAge.Value)
                errors.Add(ValidationError.StaleTimestamp);

            if (vibration < _options.MinVibration ||
                vibration > _options.MaxVibration ||
                temp < _options.MinTemp ||
                temp > _options.MaxTemp ||
                !double.IsFinite(vibration) ||
                !double.IsFinite(temp))
                errors.Add(ValidationError.OutOfRange);

            if (errors.Count > 0)
                return Reject(errors);

            // Thread-safe duplicate detection
            lock (_sync)
            {
                if (!_seenTimestamps.TryGetValue(deviceId!, out var history))
                {
                    history = (
                        new Queue<DateTime>(),
                        new HashSet<DateTime>()
                    );

                    _seenTimestamps[deviceId!] = history;
                }

                var messageTime = timestamp.UtcDateTime;

                if (history.Seen.Contains(messageTime))
                    return Invalid(ValidationError.Duplicate);

                history.Queue.Enqueue(messageTime);
                history.Seen.Add(messageTime);

                while (history.Queue.Count >
                       _options.DuplicateHistoryPerDevice)
                {
                    var oldest = history.Queue.Dequeue();
                    history.Seen.Remove(oldest);
                }
            }

            var reading = new Reading(
                deviceId!, timestamp.UtcDateTime, vibration, temp);

            return ValidationResult.Ok(reading);
        }
    }

    private ValidationResult Invalid(ValidationError error)
    {
        _rejectionCounter.Record(error);
        return new(false, new[] { error }, null);
    }

    private ValidationResult Reject(List<ValidationError> errors)
    {
        foreach (var error in errors)
            _rejectionCounter.Record(error);

        return new(false, errors, null);
    }
}
