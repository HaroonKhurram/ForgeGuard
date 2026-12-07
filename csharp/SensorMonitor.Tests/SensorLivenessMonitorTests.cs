using SensorMonitor.Ingest.Validation;

namespace SensorMonitor.Tests;

public class SensorLivenessMonitorTests
{
    [Fact]
    public void RecordHeartbeat_UpdatesLastSeen()
    {
        var monitor = new SensorLivenessMonitor();

        var time = new DateTime(
            2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        monitor.RecordHeartbeat("pump1", time);

        Assert.Equal(time, monitor.GetLastSeen("pump1"));
    }

    [Fact]
    public void GetSilentDevices_DetectsInactiveSensor()
    {
        var monitor = new SensorLivenessMonitor();

        var now = new DateTime(
            2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        monitor.RecordHeartbeat("pump1", now.AddMinutes(-10));
        monitor.RecordHeartbeat("pump2", now.AddMinutes(-1));

        var silent = monitor.GetSilentDevices(
            TimeSpan.FromMinutes(5), now);

        Assert.Contains("pump1", silent);
        Assert.DoesNotContain("pump2", silent);
    }
}