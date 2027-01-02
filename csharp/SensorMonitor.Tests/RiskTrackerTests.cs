using SensorMonitor.Core.Alerting;

namespace SensorMonitor.Tests;

public sealed class RiskTrackerTests
{
    [Fact]
    public void Transitions_FollowSrsTable4_1_AndNeverJumpCriticalToNormalDirectly()
    {
        var tracker = new RiskTracker(new RiskTrackerOptions
        {
            WarningConsecutiveCount = 3,
            CriticalConsecutiveCount = 3,
            RecoveryNormalCount = 2
        });

        Assert.Equal(MachineOperationalState.Normal, tracker.GetState("pump1"));

        // 2 anomalies keep Normal
        Assert.False(tracker.RecordScore("pump1", 0.9, true).Changed);
        Assert.False(tracker.RecordScore("pump1", 0.9, true).Changed);
        Assert.Equal(MachineOperationalState.Normal, tracker.GetState("pump1"));

        // 3rd consecutive anomaly -> Warning
        var w = tracker.RecordScore("pump1", 0.95, true);
        Assert.True(w.Changed);
        Assert.Equal(MachineOperationalState.Warning, w.Current);

        // 3 more consecutive anomalies -> Critical
        tracker.RecordScore("pump1", 0.96, true);
        tracker.RecordScore("pump1", 0.97, true);
        var c = tracker.RecordScore("pump1", 0.98, true);
        Assert.True(c.Changed);
        Assert.Equal(MachineOperationalState.Critical, c.Current);

        // Normal window from Critical MUST step down to Warning first, never Normal directly
        var stepDown = tracker.RecordScore("pump1", 0.1, false);
        Assert.True(stepDown.Changed);
        Assert.Equal(MachineOperationalState.Critical, stepDown.Previous);
        Assert.Equal(MachineOperationalState.Warning, stepDown.Current);

        // RecoveryNormalCount = 2 from Warning -> Normal
        Assert.False(tracker.RecordScore("pump1", 0.1, false).Changed);
        var rec = tracker.RecordScore("pump1", 0.1, false);
        Assert.True(rec.Changed);
        Assert.Equal(MachineOperationalState.Normal, rec.Current);
    }

    [Theory]
    [InlineData(MachineOperationalState.Normal)]
    [InlineData(MachineOperationalState.Warning)]
    [InlineData(MachineOperationalState.Critical)]
    public void OfflineAndReconnect_WorkFromAnyRiskState(MachineOperationalState start)
    {
        var tracker = new RiskTracker(new RiskTrackerOptions
        {
            WarningConsecutiveCount = 1,
            CriticalConsecutiveCount = 1,
            RecoveryNormalCount = 1
        });

        if (start >= MachineOperationalState.Warning) tracker.RecordScore("pump2", 0.9, true);
        if (start == MachineOperationalState.Critical) tracker.RecordScore("pump2", 0.9, true);
        Assert.Equal(start, tracker.GetState("pump2"));

        var off = tracker.MarkOffline("pump2");
        Assert.True(off.Changed);
        Assert.Equal(MachineOperationalState.SensorOffline, off.Current);

        // Scores arriving while offline do not override SensorOffline
        Assert.False(tracker.RecordScore("pump2", 0.1, false).Changed);
        Assert.Equal(MachineOperationalState.SensorOffline, tracker.GetState("pump2"));

        var on = tracker.MarkOnline("pump2");
        Assert.True(on.Changed);
        Assert.Equal(MachineOperationalState.Normal, on.Current);
    }
}
