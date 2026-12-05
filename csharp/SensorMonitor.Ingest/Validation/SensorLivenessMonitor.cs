
using System.Collections.Concurrent;

namespace SensorMonitor.Ingest.Validation;

public sealed class SensorLivenessMonitor
{
    private readonly ConcurrentDictionary<string, DateTime> _lastSeen =
        new(StringComparer.OrdinalIgnoreCase);

    public void RecordHeartbeat(string deviceId, DateTime timeUtc)
    {
        _lastSeen.AddOrUpdate(
            deviceId,
            timeUtc,
            (_, _) => timeUtc);
    }

    public IReadOnlyList<string> GetSilentDevices(
        TimeSpan timeout,
        DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;

        return _lastSeen
            .Where(device => now - device.Value > timeout)
            .Select(device => device.Key)
            .ToList();
    }

    public DateTime? GetLastSeen(string deviceId)
    {
        return _lastSeen.TryGetValue(deviceId, out var time)
            ? time
            : null;
    }
}
