namespace SensorMonitor.Core.Resilience;

public sealed record CircuitTransitionEvent(
    CircuitState FromState,
    CircuitState ToState,
    DateTimeOffset Timestamp,
    string Reason);

/// <summary>
/// Three-state Circuit Breaker (Closed / Open / Half-Open) with bounded retry queuing,
/// rate-limited recovery drain, and fast-tier threshold alert fallback (Task N8).
/// </summary>
public sealed class InferenceCircuitBreaker
{
    private readonly IMlInferenceClient _mlClient;
    private readonly Func<InferenceWindowRequest, bool> _thresholdFallbackEvaluator;
    private readonly CircuitBreakerOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly BoundedInferenceQueue _retryQueue;
    private readonly object _stateLock = new();
    private readonly List<CircuitTransitionEvent> _transitionLog = new();

    private CircuitState _state = CircuitState.Closed;
    private int _consecutiveFailures;
    private DateTimeOffset _openedAt;
    private bool _halfOpenProbeInFlight;

    private long _drainedWindowsCount;
    private long _fallbackEvaluationsCount;

    public InferenceCircuitBreaker(
        IMlInferenceClient mlClient,
        Func<InferenceWindowRequest, bool> thresholdFallbackEvaluator,
        CircuitBreakerOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _mlClient = mlClient ?? throw new ArgumentNullException(nameof(mlClient));
        _thresholdFallbackEvaluator = thresholdFallbackEvaluator ?? throw new ArgumentNullException(nameof(thresholdFallbackEvaluator));
        _options = options ?? new CircuitBreakerOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;

        _retryQueue = new BoundedInferenceQueue(
            _options.MaxQueueCapacity,
            _options.OverflowPolicy,
            _options.MaxWindowAge,
            _timeProvider);
    }

    public CircuitState State
    {
        get { lock (_stateLock) { return _state; } }
    }

    public bool IsMlServiceOnline => State == CircuitState.Closed;

    public int QueueDepth => _retryQueue.Count;

    public long DroppedWindowsCount => _retryQueue.DroppedCount;

    public long ExpiredWindowsCount => _retryQueue.ExpiredCount;

    public long DrainedWindowsCount => Interlocked.Read(ref _drainedWindowsCount);

    public long FallbackEvaluationsCount => Interlocked.Read(ref _fallbackEvaluationsCount);

    public IReadOnlyList<CircuitTransitionEvent> TransitionLog
    {
        get { lock (_stateLock) { return _transitionLog.ToArray(); } }
    }

    /// <summary>
    /// Raised whenever ml_service_online flips between true (Closed) and false (Open/HalfOpen).
    /// </summary>
    public event Action<bool>? MlServiceAvailabilityChanged;

    /// <summary>
    /// Raised on every Closed / Open / HalfOpen state transition for observability logging.
    /// </summary>
    public event Action<CircuitTransitionEvent>? StateTransitioned;

    /// <summary>
    /// Evaluates an inference window through the circuit breaker.
    /// Automatically falls back to fast-tier threshold checks and buffers windows when Open.
    /// </summary>
    public async Task<ProtectedInferenceResult> ExecuteAsync(
        InferenceWindowRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        bool shouldAttemptCall = false;
        bool isHalfOpenProbe = false;

        lock (_stateLock)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();

            if (_state == CircuitState.Open)
            {
                if (now - _openedAt >= _options.CooldownDuration)
                {
                    TransitionToLocked(CircuitState.HalfOpen, "Cooldown elapsed; entering Half-Open probe.");
                }
            }

            if (_state == CircuitState.Closed)
            {
                shouldAttemptCall = true;
            }
            else if (_state == CircuitState.HalfOpen && !_halfOpenProbeInFlight)
            {
                _halfOpenProbeInFlight = true;
                shouldAttemptCall = true;
                isHalfOpenProbe = true;
            }
        }

        if (!shouldAttemptCall)
        {
            return HandleUnavailableFallback(request);
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_options.PerRequestTimeout);

            InferenceScoreResponse response = await _mlClient.ScoreWindowAsync(request, timeoutCts.Token);

            OnCallSucceeded(isHalfOpenProbe);
            return new ProtectedInferenceResult(
                ScoredByMl: true,
                MlResponse: response,
                UsedThresholdFallback: false,
                FallbackThresholdExceeded: false,
                QueuedForRetry: false,
                CurrentState: State,
                IsMlServiceOnline: IsMlServiceOnline);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            OnCallFailed(isHalfOpenProbe, ex.GetType().Name);
            return HandleUnavailableFallback(request);
        }
    }

    /// <summary>
    /// Drains queued non-expired windows at a rate-limited pace after the circuit closes.
    /// Stops immediately if the ML service fails again during recovery.
    /// </summary>
    public async Task<int> DrainQueuedWindowsAsync(
        Action<InferenceWindowRequest, InferenceScoreResponse>? onScored = null,
        CancellationToken ct = default)
    {
        int drained = 0;

        while (!ct.IsCancellationRequested && State == CircuitState.Closed)
        {
            if (!_retryQueue.TryDequeueValid(out QueuedInferenceWindow? item) || item is null)
            {
                break;
            }

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(_options.PerRequestTimeout);

                InferenceScoreResponse response = await _mlClient.ScoreWindowAsync(item.Request, timeoutCts.Token);
                onScored?.Invoke(item.Request, response);
                drained++;
                Interlocked.Increment(ref _drainedWindowsCount);

                if (_options.DrainInterval > TimeSpan.Zero && _retryQueue.Count > 0)
                {
                    await Task.Delay(_options.DrainInterval, _timeProvider, ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                int nextAttempt = item.DrainAttempts + 1;
                if (nextAttempt <= _options.MaxDrainRetries)
                {
                    _retryQueue.TryRequeueFront(item with { DrainAttempts = nextAttempt });
                }

                OnCallFailed(wasHalfOpenProbe: false, $"DrainFailure:{ex.GetType().Name}");
                break;
            }
        }

        return drained;
    }

    private ProtectedInferenceResult HandleUnavailableFallback(InferenceWindowRequest request)
    {
        bool queued = _retryQueue.Enqueue(request);
        bool thresholdTripped = _thresholdFallbackEvaluator(request);
        Interlocked.Increment(ref _fallbackEvaluationsCount);

        CircuitState current = State;
        return new ProtectedInferenceResult(
            ScoredByMl: false,
            MlResponse: null,
            UsedThresholdFallback: true,
            FallbackThresholdExceeded: thresholdTripped,
            QueuedForRetry: queued,
            CurrentState: current,
            IsMlServiceOnline: current == CircuitState.Closed);
    }

    private void OnCallSucceeded(bool wasHalfOpenProbe)
    {
        CircuitTransitionEvent? transition = null;
        bool? onlineNotification = null;

        lock (_stateLock)
        {
            _consecutiveFailures = 0;
            if (wasHalfOpenProbe)
            {
                _halfOpenProbeInFlight = false;
            }

            if (_state != CircuitState.Closed)
            {
                transition = CreateTransitionLocked(CircuitState.Closed, "ML probe succeeded; circuit closed.");
                onlineNotification = true;
            }
        }

        RaiseNotifications(transition, onlineNotification);
    }

    private void OnCallFailed(bool wasHalfOpenProbe, string reason)
    {
        CircuitTransitionEvent? transition = null;
        bool? onlineNotification = null;

        lock (_stateLock)
        {
            if (wasHalfOpenProbe)
            {
                _halfOpenProbeInFlight = false;
                _openedAt = _timeProvider.GetUtcNow();
                transition = CreateTransitionLocked(CircuitState.Open, $"Half-Open probe failed ({reason}); reopening.");
                onlineNotification = false;
            }
            else if (_state == CircuitState.Closed)
            {
                _consecutiveFailures++;
                if (_consecutiveFailures >= _options.FailureThreshold)
                {
                    _openedAt = _timeProvider.GetUtcNow();
                    transition = CreateTransitionLocked(
                        CircuitState.Open,
                        $"Reached {_consecutiveFailures} consecutive failures ({reason}).");
                    onlineNotification = false;
                }
            }
        }

        RaiseNotifications(transition, onlineNotification);
    }

    private void TransitionToLocked(CircuitState target, string reason)
    {
        CircuitTransitionEvent ev = CreateTransitionLocked(target, reason);
        StateTransitioned?.Invoke(ev);
    }

    private CircuitTransitionEvent CreateTransitionLocked(CircuitState target, string reason)
    {
        var ev = new CircuitTransitionEvent(_state, target, _timeProvider.GetUtcNow(), reason);
        _state = target;
        _transitionLog.Add(ev);
        return ev;
    }

    private void RaiseNotifications(CircuitTransitionEvent? transition, bool? onlineNotification)
    {
        if (transition is not null)
        {
            StateTransitioned?.Invoke(transition);
        }
        if (onlineNotification.HasValue)
        {
            MlServiceAvailabilityChanged?.Invoke(onlineNotification.Value);
        }
    }
}