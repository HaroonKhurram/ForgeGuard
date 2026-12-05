using SensorMonitor.Ingest.Validation;
using Xunit;

namespace SensorMonitor.Tests;

public class MessageValidatorTests
{
    private readonly MessageValidator _validator = new();

    private const string Topic = "factory/line1/pump1/telemetry";
    private const string ValidJson =
        """{"device_id":"pump1","time":"2026-12-01T10:00:00Z","vibration":0.52,"temp":61.4}""";

    private static readonly DateTime Now =
        new(2026, 12, 1, 10, 1, 0, DateTimeKind.Utc);

    [Fact]
    public void ValidMessage_IsAccepted()
    {
        var result = _validator.Validate(Topic, ValidJson, Now);
        Assert.True(result.IsValid);
        Assert.NotNull(result.Reading);
    }

    [Fact]
    public void MalformedJson_IsRejected()
    {
        var result = _validator.Validate(Topic, "{invalid}", Now);
        Assert.Contains(ValidationError.MalformedJson, result.Errors);
    }

    [Fact]
    public void UnknownDevice_IsRejected()
    {
        const string json =
            """{"device_id":"pump9","time":"2026-12-01T10:00:00Z","vibration":0.52,"temp":61.4}""";

        var result = _validator.Validate(
            "factory/line1/pump9/telemetry", json, Now);

        Assert.Contains(ValidationError.UnknownDevice, result.Errors);
    }

    [Fact]
    public void TopicMismatch_IsRejected()
    {
        var result = _validator.Validate(
            "factory/line1/pump2/telemetry", ValidJson, Now);

        Assert.Contains(ValidationError.TopicMismatch, result.Errors);
    }

    [Fact]
    public void BadTimestamp_IsRejected()
    {
        const string json =
            """{"device_id":"pump1","time":"not-a-date","vibration":0.52,"temp":61.4}""";

        var result = _validator.Validate(Topic, json, Now);
        Assert.Contains(ValidationError.BadTimestamp, result.Errors);
    }

    [Fact]
    public void OutOfRangeReading_IsRejected()
    {
        const string json =
            """{"device_id":"pump1","time":"2026-12-01T10:00:00Z","vibration":150,"temp":61.4}""";

        var result = _validator.Validate(Topic, json, Now);
        Assert.Contains(ValidationError.OutOfRange, result.Errors);
    }

    [Fact]
    public void MissingField_IsRejected()
    {
        const string json =
            """{"device_id":"pump1","time":"2026-12-01T10:00:00Z","temp":61.4}""";

        var result = _validator.Validate(Topic, json, Now);
        Assert.Contains(ValidationError.MissingField, result.Errors);
    }
    [Fact]
public void DuplicateMessage_IsRejected()
{
    var firstResult = _validator.Validate(Topic, ValidJson, Now);
    var secondResult = _validator.Validate(Topic, ValidJson, Now);

    Assert.True(firstResult.IsValid);
    Assert.Contains(ValidationError.Duplicate, secondResult.Errors);
}
[Fact]
public void RejectionCounter_TracksRejectedMessages()
{
    _validator.Validate(Topic, "{invalid}", Now);

    Assert.Equal(
        1,
        _validator.Rejections.GetCount(ValidationError.MalformedJson));
}

[Fact]
public void DuplicateDetection_IsThreadSafe()
{
    var validator = new MessageValidator();
    var results = new System.Collections.Concurrent.ConcurrentBag<ValidationResult>();

    Parallel.For(0, 20, _ =>
    {
        results.Add(validator.Validate(Topic, ValidJson, Now));
    });

   Assert.Single(results, r => r.IsValid);

    Assert.Equal(
        19,
        results.Count(r => r.Errors.Contains(ValidationError.Duplicate)));
}
}
