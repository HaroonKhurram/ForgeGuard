using SensorMonitor.Core.Alerting;

namespace SensorMonitor.Tests.Alerting;

public class MachineAlertCoordinatorTests
{
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    [Fact]
    public void RegisterAndTryGetMachine_O1Lookup_ReturnsRegisteredState()
    {
        var coordinator = new MachineAlertCoordinator();
        coordinator.RegisterMachine("pump1", "Main Cooling Pump 1", "line1");

        Assert.Equal(1, coordinator.MachineCount);
        Assert.True(coordinator.TryGetMachine("PUMP1", out MachineRecord? pump));
        Assert.Equal("Main Cooling Pump 1", pump!.DisplayName);
        Assert.Equal(MachineOperationalState.Normal, pump.Status);

        Assert.False(coordinator.TryGetMachine("unknown-pump", out _));
    }

    [Fact]
    public void ProcessTelemetry_CooldownActive_SuppressesRepeatedFloodAlertsUntilExpiry()
    {
        var clock = new ManualTimeProvider();
        var coordinator = new MachineAlertCoordinator(timeProvider: clock);
        coordinator.RegisterMachine("pump1", "Pump 1");
        coordinator.ConfigureSensorThreshold(new SensorThresholdConfig(
            "pump1",
            "vibration",
            WarningLimit: 1.0,
            CriticalLimit: 2.0,
            CooldownDuration: TimeSpan.FromSeconds(30)));

        // 1st breach at t=0s -> raises Warning alert
        var first = coordinator.ProcessTelemetry("pump1", vibration: 1.35, temperature: 55.0);
        Assert.Single(first.RaisedAlerts);
        Assert.Equal(AlertSeverity.Warning, first.RaisedAlerts[0].Severity);
        Assert.Equal(MachineOperationalState.Warning, first.CurrentStatus);

        // 2nd breach at t=10s (within 30s cooldown) -> suppressed, status remains Warning
        clock.Advance(TimeSpan.FromSeconds(10));
        var second = coordinator.ProcessTelemetry("pump1", vibration: 1.42, temperature: 56.0);
        Assert.Empty(second.RaisedAlerts);
        Assert.Equal(1, second.SuppressedByCooldownCount);
        Assert.Equal(MachineOperationalState.Warning, second.CurrentStatus);

        // 3rd breach at t=31s (cooldown expired) -> raises fresh Warning alert
        clock.Advance(TimeSpan.FromSeconds(21));
        var third = coordinator.ProcessTelemetry("pump1", vibration: 1.50, temperature: 57.0);
        Assert.Single(third.RaisedAlerts);
        Assert.Equal(2, coordinator.TotalAlertsRaised);
        Assert.Equal(1, coordinator.SuppressedAlertsCount);
    }

    [Fact]
    public void ProcessTelemetry_EscalationFromWarningToCritical_FiresImmediatelyDuringWarningCooldown()
    {
        var clock = new ManualTimeProvider();
        var coordinator = new MachineAlertCoordinator(timeProvider: clock);
        coordinator.RegisterMachine("pump2", "Pump 2");
        coordinator.ConfigureSensorThreshold(new SensorThresholdConfig(
            "pump2",
            "temperature",
            WarningLimit: 75.0,
            CriticalLimit: 90.0,
            CooldownDuration: TimeSpan.FromSeconds(60)));

        var warningOutcome = coordinator.ProcessTelemetry("pump2", vibration: 0.4, temperature: 78.0);
        Assert.Single(warningOutcome.RaisedAlerts);
        Assert.Equal(AlertSeverity.Warning, warningOutcome.RaisedAlerts[0].Severity);

        // 5 seconds later, temperature spikes past CriticalLimit -> must NOT be blocked by Warning cooldown
        clock.Advance(TimeSpan.FromSeconds(5));
        var criticalOutcome = coordinator.ProcessTelemetry("pump2", vibration: 0.4, temperature: 94.5);
        Assert.Single(criticalOutcome.RaisedAlerts);
        Assert.Equal(AlertSeverity.Critical, criticalOutcome.RaisedAlerts[0].Severity);
        Assert.Equal(MachineOperationalState.Critical, criticalOutcome.CurrentStatus);
    }

    [Fact]
    public void ResetCooldown_ManualAndNormalReturnRules_AllowImmediateAlertOnNextBreach()
    {
        var clock = new ManualTimeProvider();
        var coordinator = new MachineAlertCoordinator(
            resetCooldownOnNormal: true,
            timeProvider: clock);
        coordinator.RegisterMachine("pump3", "Pump 3");
        coordinator.ConfigureSensorThreshold(new SensorThresholdConfig(
            "pump3",
            "vibration",
            WarningLimit: 1.0,
            CriticalLimit: 2.0,
            CooldownDuration: TimeSpan.FromMinutes(5)));

        // Breach -> Alert #1
        Assert.Single(coordinator.ProcessTelemetry("pump3", vibration: 1.2, temperature: 50.0).RaisedAlerts);

        // Return to normal -> resets cooldown because resetCooldownOnNormal = true
        var normalOutcome = coordinator.ProcessTelemetry("pump3", vibration: 0.3, temperature: 50.0);
        Assert.Equal(MachineOperationalState.Normal, normalOutcome.CurrentStatus);

        // Immediate re-breach within 5-minute window -> fires Alert #2
        Assert.Single(coordinator.ProcessTelemetry("pump3", vibration: 1.25, temperature: 50.0).RaisedAlerts);

        // Manual ResetCooldown also clears timer immediately
        coordinator.ResetCooldown("pump3", "vibration");
        Assert.Single(coordinator.ProcessTelemetry("pump3", vibration: 1.30, temperature: 50.0).RaisedAlerts);
        Assert.Equal(3, coordinator.TotalAlertsRaised);
    }

    [Fact]
    public void EvaluateOfflineMachines_SilentMachineExceedsTimeout_TransitionsToSensorOfflineAndRecovers()
    {
        var clock = new ManualTimeProvider();
        var statusTransitions = new List<MachineStatusChangeEvent>();
        var coordinator = new MachineAlertCoordinator(
            offlineTimeout: TimeSpan.FromSeconds(15),
            timeProvider: clock);
        coordinator.MachineStatusChanged += ev => statusTransitions.Add(ev);

        coordinator.RegisterMachine("pump1", "Pump 1");
        clock.Advance(TimeSpan.FromSeconds(16));

        var offlineChanges = coordinator.EvaluateOfflineMachines();
        Assert.Single(offlineChanges);
        Assert.Equal(MachineOperationalState.SensorOffline, offlineChanges[0].CurrentStatus);
        Assert.Equal(1, coordinator.TotalAlertsRaised);

        // Resuming telemetry restores Normal status
        var resumed = coordinator.ProcessTelemetry("pump1", vibration: 0.45, temperature: 60.0);
        Assert.Equal(MachineOperationalState.Normal, resumed.CurrentStatus);
        Assert.Equal(2, statusTransitions.Count);
    }
}