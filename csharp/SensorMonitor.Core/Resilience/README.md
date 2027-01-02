# Task N8 — Three-State Circuit Breaker & Bounded Inference Queue

## State Machine (`InferenceCircuitBreaker`)
- **Closed:** Inference windows are forwarded to `IMlInferenceClient` (`POST /score`) with a configurable per-request timeout (`500 ms` default). Consecutive failures/timeouts increment the failure counter.
- **Open:** After `FailureThreshold` (`3` default) consecutive failures, the circuit trips `Open`, emits `MlServiceAvailabilityChanged(false)` (`ml_service_online: false`), buffers incoming windows into `BoundedInferenceQueue`, and evaluates fast-tier threshold alerts immediately without waiting for Python.
- **Half-Open:** Once `CooldownDuration` (`15 s` default) elapses, one controlled probe window is allowed through. If it succeeds, the circuit transitions back to `Closed` (`ml_service_online: true`) and drains valid queued windows; if it fails, the circuit immediately reopens.

## Bounded Queue, TTL & Recovery Drain Policy
- **Bounded Capacity (`MaxQueueCapacity = 100`):** Prevents unbounded memory growth during prolonged ML outages.
- **Overflow Rule (`DropOldest` default):** Evicts the oldest queued window and increments `DroppedWindowsCount` so current-state telemetry is prioritized.
- **Time-To-Live (`MaxWindowAge = 30 s`):** Stale windows older than `MaxWindowAge` are discarded during drain (`ExpiredWindowsCount`) rather than generating delayed false alarms.
- **Rate-Limited Drain (`DrainInterval = 100 ms`):** Drains buffered windows gradually upon recovery and immediately aborts/requeues if the ML service fails mid-drain.
