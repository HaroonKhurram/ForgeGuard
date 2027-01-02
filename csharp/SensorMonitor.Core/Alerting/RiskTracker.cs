namespace SensorMonitor.Core.Alerting;

public sealed record RiskTrackerOptions
{
    public int WarningConsecutiveCount { get; init; } = 3;
    public int CriticalConsecutiveCount { get; init; } = 3;
    public int RecoveryNormalCount { get; init; } = 2;
}

/// <summary>
/// FR-06 / SRS Table 4.1 per-machine failure risk state machine:
/// Normal -> Warning -> Critical -> Warning -> Normal (never Critical -> Normal directly).
/// SensorOffline is entered only via MarkOffline (MQTT LWT) and exited via MarkOnline.
/// </summary>
public sealed class RiskTracker
{
    private sealed class MachineRiskState
    {
        public MachineOperationalState State = MachineOperationalState.Normal;
        public int ConsecutiveAnomalies;
        public int ConsecutiveNormals;
        public double? LatestScore;
    }

    private readonly RiskTrackerOptions _options;
    private readonly Dictionary<string, MachineRiskState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public RiskTracker(RiskTrackerOptions? options = null)
    {
        _options = options ?? new RiskTrackerOptions();
        if (_options.WarningConsecutiveCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "WarningConsecutiveCount must be > 0.");
        if (_options.CriticalConsecutiveCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "CriticalConsecutiveCount must be > 0.");
        if (_options.RecoveryNormalCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "RecoveryNormalCount must be > 0.");
    }

    public MachineOperationalState GetState(string machineId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);
        lock (_lock)
        {
            return _states.TryGetValue(machineId.Trim(), out var s)
                ? s.State
                : MachineOperationalState.Normal;
        }
    }

    public double? GetLatestScore(string machineId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);
        lock (_lock)
        {
            return _states.TryGetValue(machineId.Trim(), out var s) ? s.LatestScore : null;
        }
    }

    /// <summary>
    /// Records a valid ML scoring result. Never call this when the ML service failed or timed out.
    /// Returns the resulting state and whether a transition occurred.
    /// </summary>
    public (MachineOperationalState Previous, MachineOperationalState Current, bool Changed) RecordScore(
        string machineId,
        double score,
        bool isAnomaly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);
        string key = machineId.Trim();

        lock (_lock)
        {
            if (!_states.TryGetValue(key, out var s))
            {
                s = new MachineRiskState();
                _states[key] = s;
            }

            var prev = s.State;
            s.LatestScore = score;

            // Offline machines remain SensorOffline until MarkOnline is called on reconnect.
            if (s.State == MachineOperationalState.SensorOffline)
                return (prev, s.State, false);

            if (isAnomaly)
            {
                s.ConsecutiveAnomalies++;
                s.ConsecutiveNormals = 0;

                if (s.State == MachineOperationalState.Normal &&
                    s.ConsecutiveAnomalies >= _options.WarningConsecutiveCount)
                {
                    s.State = MachineOperationalState.Warning;
                    s.ConsecutiveAnomalies = 0;
                }
                else if (s.State == MachineOperationalState.Warning &&
                         s.ConsecutiveAnomalies >= _options.CriticalConsecutiveCount)
                {
                    s.State = MachineOperationalState.Critical;
                    s.ConsecutiveAnomalies = 0;
                }
            }
            else
            {
                s.ConsecutiveAnomalies = 0;
                s.ConsecutiveNormals++;

                // SRS Table 4.1: Critical cannot jump directly to Normal; step down to Warning first.
                if (s.State == MachineOperationalState.Critical)
                {
                    s.State = MachineOperationalState.Warning;
                    s.ConsecutiveNormals = 0;
                }
                else if (s.State == MachineOperationalState.Warning &&
                         s.ConsecutiveNormals >= _options.RecoveryNormalCount)
                {
                    s.State = MachineOperationalState.Normal;
                    s.ConsecutiveNormals = 0;
                }
            }

            return (prev, s.State, prev != s.State);
        }
    }

    public (MachineOperationalState Previous, MachineOperationalState Current, bool Changed) MarkOffline(string machineId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);
        string key = machineId.Trim();

        lock (_lock)
        {
            if (!_states.TryGetValue(key, out var s))
            {
                s = new MachineRiskState();
                _states[key] = s;
            }

            var prev = s.State;
            s.State = MachineOperationalState.SensorOffline;
            s.ConsecutiveAnomalies = 0;
            s.ConsecutiveNormals = 0;
            return (prev, s.State, prev != s.State);
        }
    }

    public (MachineOperationalState Previous, MachineOperationalState Current, bool Changed) MarkOnline(string machineId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineId);
        string key = machineId.Trim();

        lock (_lock)
        {
            if (!_states.TryGetValue(key, out var s))
            {
                s = new MachineRiskState();
                _states[key] = s;
                return (MachineOperationalState.Normal, MachineOperationalState.Normal, false);
            }

            var prev = s.State;
            if (prev == MachineOperationalState.SensorOffline)
            {
                s.State = MachineOperationalState.Normal;
                s.ConsecutiveAnomalies = 0;
                s.ConsecutiveNormals = 0;
            }
            return (prev, s.State, prev != s.State);
        }
    }
}
