# Task D10 — O(1) Machine Registry & Per-Sensor Cooldown Alert Engine

## Data Structures & Complexity
- **Machine Registry (`Dictionary<string, MachineRecord>`):** $O(1)$ average-time lookup, status update, and sensor snapshot retrieval by `machineId` (`pump1`, `pump2`, `pump3`).
- **Threshold Table (`Dictionary<(MachineId, SensorType), SensorThresholdConfig>`):** $O(1)$ per-sensor warning/critical limit resolution.
- **Per-Sensor Cooldown Map (`Dictionary<(MachineId, SensorType, AlertSeverity), DateTimeOffset>`):** $O(1)$ deduplication preventing repeated threshold breaches within `CooldownDuration` from flooding SignalR (`AlertRaised`) or database logs.

## Cooldown & Reset Rules
1. **Suppression Window:** Repeated breaches at the same `(MachineId, SensorType, Severity)` within `CooldownDuration` update machine operational status without emitting duplicate alerts (`SuppressedAlertsCount`).
2. **Severity Escalation:** A `Critical` breach fires immediately even if a `Warning` cooldown is active for that sensor.
3. **Reset Policy:** Operators can clear timers via `ResetCooldown(machineId, sensorType)`, or enable `resetCooldownOnNormal: true` to clear timers automatically once readings return below `WarningLimit`.
4. **Offline Detection:** `EvaluateOfflineMachines()` transitions silent machines exceeding `offlineTimeout` to `SensorOffline` and emits a single connectivity alert.
