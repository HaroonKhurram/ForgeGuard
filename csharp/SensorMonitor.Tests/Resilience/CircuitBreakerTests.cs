using SensorMonitor.Core.Resilience;

namespace SensorMonitor.Tests.Resilience;

public class CircuitBreakerTests
{
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class StubMlClient : IMlInferenceClient
    {
        public bool ShouldFail { get; set; }
        public TimeSpan SimulatedLatency { get; set; } = TimeSpan.Zero;
        public int CallsReceived { get; private set; }
        public List<string> ScoredDeviceIds { get; } = new();

        public async Task<InferenceScoreResponse> ScoreWindowAsync(
            InferenceWindowRequest request,
            CancellationToken ct = default)
        {
            CallsReceived++;

            if (SimulatedLatency > TimeSpan.Zero)
            {
                await Task.Delay(SimulatedLatency, ct);
            }

            if (ShouldFail)
            {
                throw new HttpRequestException("Simulated FastAPI ML service offline.");
            }

            ScoredDeviceIds.Add(request.DeviceId);
            return new InferenceScoreResponse(0.12, false, "lstm-v1");
        }
    }

    private static InferenceWindowRequest MakeWindow(
        string deviceId = "pump1",
        double maxVibration = 0.45,
        double maxTemp = 60.0)
    {
        var ts = DateTimeOffset.UtcNow;
        return new InferenceWindowRequest(
            deviceId,
            ts,
            new[] { new SensorSamplePoint(ts, maxVibration, maxTemp) });
    }

    private static bool SimpleThresholdFallback(InferenceWindowRequest req) =>
        req.Samples.Any(s => s.Vibration > 1.5 || s.Temperature > 85.0);

    [Fact]
    public async Task ExecuteAsync_ConsecutiveFailuresReachThreshold_OpensCircuitAndUsesFallback()
    {
        var clock = new ManualTimeProvider();
        var mlClient = new StubMlClient { ShouldFail = true };
        var availabilityEvents = new List<bool>();

        var breaker = new InferenceCircuitBreaker(
            mlClient,
            SimpleThresholdFallback,
            new CircuitBreakerOptions { FailureThreshold = 3, MaxQueueCapacity = 10 },
            clock);
        breaker.MlServiceAvailabilityChanged += online => availabilityEvents.Add(online);

        // First 2 failures stay Closed; 3rd failure trips circuit to Open
        var r1 = await breaker.ExecuteAsync(MakeWindow("pump1", maxVibration: 0.4));
        Assert.Equal(CircuitState.Closed, r1.CurrentState);
        Assert.True(r1.QueuedForRetry);

        var r2 = await breaker.ExecuteAsync(MakeWindow("pump1", maxVibration: 0.4));
        Assert.Equal(CircuitState.Closed, r2.CurrentState);

        var r3 = await breaker.ExecuteAsync(MakeWindow("pump1", maxVibration: 2.1)); // Spike > 1.5
        Assert.Equal(CircuitState.Open, r3.CurrentState);
        Assert.False(r3.IsMlServiceOnline);
        Assert.True(r3.UsedThresholdFallback);
        Assert.True(r3.FallbackThresholdExceeded);
        Assert.Equal(new[] { false }, availabilityEvents);

        // 4th call while Open fails fast without hitting ML client, while threshold fallback still runs
        int callsBefore = mlClient.CallsReceived;
        var r4 = await breaker.ExecuteAsync(MakeWindow("pump2", maxTemp: 92.0)); // Temp > 85
        Assert.Equal(callsBefore, mlClient.CallsReceived);
        Assert.True(r4.UsedThresholdFallback);
        Assert.True(r4.FallbackThresholdExceeded);
        Assert.Equal(4, breaker.QueueDepth);
    }

    [Fact]
    public async Task ExecuteAsync_PerRequestTimeoutExceeded_CountsAsQualifyingFailure()
    {
        var mlClient = new StubMlClient
        {
            ShouldFail = false,
            SimulatedLatency = TimeSpan.FromMilliseconds(250)
        };

        var breaker = new InferenceCircuitBreaker(
            mlClient,
            SimpleThresholdFallback,
            new CircuitBreakerOptions
            {
                FailureThreshold = 2,
                PerRequestTimeout = TimeSpan.FromMilliseconds(40)
            });

        await breaker.ExecuteAsync(MakeWindow("pump1"));
        Assert.Equal(CircuitState.Closed, breaker.State);

        await breaker.ExecuteAsync(MakeWindow("pump1"));
        Assert.Equal(CircuitState.Open, breaker.State);
    }

    [Fact]
    public async Task BoundedQueue_DropOldestPolicy_EvictsOldestAndRetainsNewest()
    {
        var clock = new ManualTimeProvider();
        var mlClient = new StubMlClient { ShouldFail = true };

        var breaker = new InferenceCircuitBreaker(
            mlClient,
            SimpleThresholdFallback,
            new CircuitBreakerOptions
            {
                FailureThreshold = 1,
                MaxQueueCapacity = 3,
                OverflowPolicy = QueueOverflowPolicy.DropOldest,
                CooldownDuration = TimeSpan.FromSeconds(10)
            },
            clock);

        await breaker.ExecuteAsync(MakeWindow("pump1-oldest"));
        await breaker.ExecuteAsync(MakeWindow("pump2"));
        await breaker.ExecuteAsync(MakeWindow("pump3"));
        await breaker.ExecuteAsync(MakeWindow("pump4-newest"));

        Assert.Equal(3, breaker.QueueDepth);
        Assert.Equal(1, breaker.DroppedWindowsCount);

        // Recover service and drain: pump1-oldest should have been evicted
        mlClient.ShouldFail = false;
        clock.Advance(TimeSpan.FromSeconds(11));
        await breaker.ExecuteAsync(MakeWindow("probe"));
        Assert.Equal(CircuitState.Closed, breaker.State);

        int drained = await breaker.DrainQueuedWindowsAsync();
        Assert.Equal(3, drained);
        Assert.DoesNotContain("pump1-oldest", mlClient.ScoredDeviceIds);
        Assert.Contains("pump4-newest", mlClient.ScoredDeviceIds);
    }

    [Fact]
    public async Task BoundedQueue_RejectNewestPolicy_RejectsWhenFull()
    {
        var mlClient = new StubMlClient { ShouldFail = true };
        var breaker = new InferenceCircuitBreaker(
            mlClient,
            SimpleThresholdFallback,
            new CircuitBreakerOptions
            {
                FailureThreshold = 1,
                MaxQueueCapacity = 2,
                OverflowPolicy = QueueOverflowPolicy.RejectNewest
            });

        var r1 = await breaker.ExecuteAsync(MakeWindow("w1"));
        var r2 = await breaker.ExecuteAsync(MakeWindow("w2"));
        var r3 = await breaker.ExecuteAsync(MakeWindow("w3"));

        Assert.True(r1.QueuedForRetry);
        Assert.True(r2.QueuedForRetry);
        Assert.False(r3.QueuedForRetry);
        Assert.Equal(2, breaker.QueueDepth);
        Assert.Equal(1, breaker.DroppedWindowsCount);
    }

    [Fact]
    public async Task FullLifecycle_ClosedToOpenToHalfOpenToClosed_DiscardsExpiredAndDrainsValid()
    {
        var clock = new ManualTimeProvider();
        var mlClient = new StubMlClient { ShouldFail = true };

        var breaker = new InferenceCircuitBreaker(
            mlClient,
            SimpleThresholdFallback,
            new CircuitBreakerOptions
            {
                FailureThreshold = 2,
                CooldownDuration = TimeSpan.FromSeconds(15),
                MaxWindowAge = TimeSpan.FromSeconds(20),
                DrainInterval = TimeSpan.FromMilliseconds(5)
            },
            clock);

        // 1. Trip circuit Open at t=0s (2 expired windows queued)
        await breaker.ExecuteAsync(MakeWindow("stale-1"));
        await breaker.ExecuteAsync(MakeWindow("stale-2"));
        Assert.Equal(CircuitState.Open, breaker.State);

        // 2. Advance 16s (> 15s cooldown) -> HalfOpen probe fails -> reopens at t=16s
        clock.Advance(TimeSpan.FromSeconds(16));
        await breaker.ExecuteAsync(MakeWindow("fresh-1"));
        Assert.Equal(CircuitState.Open, breaker.State);

        // 3. Advance another 16s (now t=32s: stale-1/2 are 32s old > 20s TTL; fresh-1 is 16s old <= 20s TTL)
        clock.Advance(TimeSpan.FromSeconds(16));
        mlClient.ShouldFail = false;

        var probeResult = await breaker.ExecuteAsync(MakeWindow("probe-ok"));
        Assert.True(probeResult.ScoredByMl);
        Assert.Equal(CircuitState.Closed, breaker.State);
        Assert.True(breaker.IsMlServiceOnline);

        // 4. Drain queue: discards 2 expired windows and scores the 1 valid window
        int drained = await breaker.DrainQueuedWindowsAsync();
        Assert.Equal(1, drained);
        Assert.Equal(2, breaker.ExpiredWindowsCount);
        Assert.Equal(0, breaker.QueueDepth);
        Assert.Contains("fresh-1", mlClient.ScoredDeviceIds);
        Assert.DoesNotContain("stale-1", mlClient.ScoredDeviceIds);
    }
}