namespace SensorMonitor.Core.Alerting;

public sealed record TelemetryEvaluationOutcome(
    bool MachineKnown,
    MachineOperationalState CurrentStatus,
    IReadOnlyList<AlertEvent> RaisedAlerts,
    int SuppressedByCooldownCount);

/// <summary>
/// O(1) Dictionary-backed machine registry and alert-generation engine
/// with per-sensor cooldown timers and configurable reset rules (Task D10).
/// </summary>
public sealed class MachineAlertCoordinator
{
    private readonly Dictionary<string, MachineRecord> _machines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string MachineId, string SensorType), SensorThresholdConfig> _thresholds = new();
    private readonly Dictionary<(string MachineId, string SensorType, AlertSeverity Severity), DateTimeOffset> _lastAlertUtc = new();

    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _offlineTimeout;
    private readonly bool _resetCooldownOnNormal;
    private readonly object _lock = new();

    private long _totalAlertsRaised;
    private long _suppressedAlertsCount;

    public MachineAlertCoordinator(
        TimeSpan? offlineTimeout = null,
        bool resetCooldownOnNormal = false,
        TimeProvider? timeProvider = null)
    {
        _offlineTimeout = offlineTimeout ?? TimeSpan.FromSeconds(10);
        _resetCooldownOnNormal = resetCooldownOnNormal;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int MachineCount
    {
        get { lock (_lock) { return _machines.Count; } }
    }

    public long TotalAlertsRaised => Interlocked.Read(ref _totalAlertsRaised);

    public long SuppressedAlertsCount => Interlocked.Read(ref _suppressedAlertsCount);

    public event Action<AlertEvent>? AlertRaised;

    public event Action<MachineStatusChangeEvent>? MachineStatusChanged;

    /// <summary>
    /// Registers or updates a machine in O(1) average time.
    /// </summary>
    public void RegisterMachine(string machineId, string displayName, string lineName = "line1")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        lock (_lock)
        {
            _machines[machineId] = new MachineRecord(
                machineId,
                displayName,
                lineName,
                MachineOperationalState.Normal,
                now);
        }
    }

    /// <summary>
    /// O(1) lookup of a registered machine's current state and latest sensor values.
    /// </summary>
    public bool TryGetMachine(string machineId, out MachineRecord? machine)
    {
        lock (_lock)
        {
            return _machines.TryGetValue(machineId, out machine);
        }
    }

    public IReadOnlyCollection<MachineRecord> GetAllMachines()
    {
        lock (_lock)
        {
            return _machines.Values.ToArray();
        }
    }

    /// <summary>
    /// Configures warning/critical thresholds and cooldown window for a specific machine + sensor pair in O(1).
    /// </summary>
    public void ConfigureSensorThreshold(SensorThresholdConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.CriticalLimit < config.WarningLimit)
        {
            throw new ArgumentException("CriticalLimit must be greater than or equal to WarningLimit.", nameof(config));
        }

        lock (_lock)
        {
            var key = (config.MachineId.ToLowerInvariant(), config.SensorType.ToLowerInvariant());
            _thresholds[key] = config;
        }
    }

    /// <summary>
    /// Removes a threshold configuration for a machine + sensor pair so no threshold alert fires for it.
    /// </summary>
    public bool RemoveSensorThreshold(string machineId, string sensorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sensorType);
        lock (_lock)
        {
            return _thresholds.Remove((machineId.ToLowerInvariant(), sensorType.ToLowerInvariant()));
        }
    }

    /// <summary>
    /// Explicitly clears active cooldown timers for a machine's sensor (e.g., after operator acknowledgement).
    /// </summary>
    public void ResetCooldown(string machineId, string sensorType)
    {
        string mKey = machineId.ToLowerInvariant();
        string sKey = sensorType.ToLowerInvariant();

        lock (_lock)
        {
            _lastAlertUtc.Remove((mKey, sKey, AlertSeverity.Warning));
            _lastAlertUtc.Remove((mKey, sKey, AlertSeverity.Critical));
            _lastAlertUtc.Remove((mKey, sKey, AlertSeverity.Info));
        }
    }

    /// <summary>
    /// Evaluates incoming vibration and temperature readings for a machine in O(1) time,
    /// updating operational status and emitting cooldown-controlled alerts.
    /// </summary>
    public TelemetryEvaluationOutcome ProcessTelemetry(
        string machineId,
        double vibration,
        double temperature,
        DateTimeOffset? timestampUtc = null)
    {
        DateTimeOffset now = timestampUtc ?? _timeProvider.GetUtcNow();
        var raised = new List<AlertEvent>();
        int suppressed = 0;
        MachineStatusChangeEvent? statusChange = null;
        MachineOperationalState resultingStatus;

        lock (_lock)
        {
            if (!_machines.TryGetValue(machineId, out MachineRecord? existing))
            {
                return new TelemetryEvaluationOutcome(
                    MachineKnown: false,
                    CurrentStatus: MachineOperationalState.SensorOffline,
                    RaisedAlerts: Array.Empty<AlertEvent>(),
                    SuppressedByCooldownCount: 0);
            }

            // Clear any prior SensorOffline cooldown once live telemetry resumes
            _lastAlertUtc.Remove((machineId.ToLowerInvariant(), "connectivity", AlertSeverity.Critical));

            var vibState = EvaluateSingleSensorLocked(machineId, "vibration", vibration, now, raised, ref suppressed);
            var tempState = EvaluateSingleSensorLocked(machineId, "temperature", temperature, now, raised, ref suppressed);

            resultingStatus = (MachineOperationalState)Math.Max((int)vibState, (int)tempState);

            if (existing.Status != resultingStatus)
            {
                statusChange = new MachineStatusChangeEvent(machineId, existing.Status, resultingStatus, now);
            }

            _machines[machineId] = existing with
            {
                Status = resultingStatus,
                LastSeenUtc = now,
                LatestVibration = vibration,
                LatestTemperature = temperature
            };
        }

        if (statusChange is not null)
        {
            MachineStatusChanged?.Invoke(statusChange);
        }

        foreach (AlertEvent alert in raised)
        {
            AlertRaised?.Invoke(alert);
        }

        return new TelemetryEvaluationOutcome(
            MachineKnown: true,
            CurrentStatus: resultingStatus,
            RaisedAlerts: raised,
            SuppressedByCooldownCount: suppressed);
    }

    /// <summary>
    /// Scans registered machines and transitions any silent machine exceeding OfflineTimeout to SensorOffline.
    /// </summary>
    public IReadOnlyList<MachineStatusChangeEvent> EvaluateOfflineMachines()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        var transitions = new List<MachineStatusChangeEvent>();
        var offlineAlerts = new List<AlertEvent>();

        lock (_lock)
        {
            foreach (string id in _machines.Keys.ToArray())
            {
                MachineRecord record = _machines[id];
                if (record.Status == MachineOperationalState.SensorOffline)
                {
                    continue;
                }

                if (now - record.LastSeenUtc > _offlineTimeout)
                {
                    _machines[id] = record with { Status = MachineOperationalState.SensorOffline };
                    transitions.Add(new MachineStatusChangeEvent(
                        id,
                        record.Status,
                        MachineOperationalState.SensorOffline,
                        now));

                    var cooldownKey = (id.ToLowerInvariant(), "connectivity", AlertSeverity.Critical);
                    if (!_lastAlertUtc.TryGetValue(cooldownKey, out DateTimeOffset lastSent) ||
                        now - lastSent >= _offlineTimeout)
                    {
                        _lastAlertUtc[cooldownKey] = now;
                        Interlocked.Increment(ref _totalAlertsRaised);
                        offlineAlerts.Add(new AlertEvent(
                            Guid.NewGuid(),
                            id,
                            "connectivity",
                            AlertCategory.SensorOffline,
                            AlertSeverity.Critical,
                            $"Machine '{id}' telemetry timed out after {_offlineTimeout.TotalSeconds:F0}s.",
                            ObservedValue: null,
                            ThresholdValue: _offlineTimeout.TotalSeconds,
                            CreatedAtUtc: now));
                    }
                }
            }
        }

        foreach (MachineStatusChangeEvent transition in transitions)
        {
            MachineStatusChanged?.Invoke(transition);
        }

        foreach (AlertEvent alert in offlineAlerts)
        {
            AlertRaised?.Invoke(alert);
        }

        return transitions;
    }

    private MachineOperationalState EvaluateSingleSensorLocked(
        string machineId,
        string sensorType,
        double value,
        DateTimeOffset now,
        List<AlertEvent> raised,
        ref int suppressed)
    {
        var thresholdKey = (machineId.ToLowerInvariant(), sensorType.ToLowerInvariant());
        if (!_thresholds.TryGetValue(thresholdKey, out SensorThresholdConfig? config))
        {
            return MachineOperationalState.Normal;
        }

        if (value < config.WarningLimit)
        {
            if (_resetCooldownOnNormal)
            {
                _lastAlertUtc.Remove((thresholdKey.Item1, thresholdKey.Item2, AlertSeverity.Warning));
                _lastAlertUtc.Remove((thresholdKey.Item1, thresholdKey.Item2, AlertSeverity.Critical));
            }
            return MachineOperationalState.Normal;
        }

        bool isCritical = value >= config.CriticalLimit;
        AlertSeverity severity = isCritical ? AlertSeverity.Critical : AlertSeverity.Warning;
        double breachedLimit = isCritical ? config.CriticalLimit : config.WarningLimit;
        MachineOperationalState state = isCritical ? MachineOperationalState.Critical : MachineOperationalState.Warning;

        var cooldownKey = (thresholdKey.Item1, thresholdKey.Item2, severity);
        if (_lastAlertUtc.TryGetValue(cooldownKey, out DateTimeOffset lastAlertTime) &&
            now - lastAlertTime < config.CooldownDuration)
        {
            suppressed++;
            Interlocked.Increment(ref _suppressedAlertsCount);
            return state;
        }

        _lastAlertUtc[cooldownKey] = now;
        Interlocked.Increment(ref _totalAlertsRaised);

        raised.Add(new AlertEvent(
            Guid.NewGuid(),
            machineId,
            sensorType,
            AlertCategory.Threshold,
            severity,
            $"{machineId} {sensorType} ({value:F2}) exceeded {severity} limit ({breachedLimit:F2}).",
            ObservedValue: value,
            ThresholdValue: breachedLimit,
            CreatedAtUtc: now));

        return state;
    }
}