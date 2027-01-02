# X1 — End-to-End Multi-Pump Replay, Integration & Failure Drills Runbook

Owner: **Amaan Mohsin** (Milestone 4, 4%)

Integrates the cross-pair ForgeGuard modules (`D1`–`D11`, `N3`–`N9`, `I5`–`I8`, `M2`) into a
reproducible end-to-end verification harness (`csharp/SensorMonitor.EndToEnd`), fixes the
repository path bug in `ml-service/i5_baseline_detectors.py`, bridges `N7` (`IMlClient`) to `N8`
(`IMlInferenceClient`), and verifies all five mandatory Section 8.1 demonstration drills.

## One-Command Automated 5-Drill Verification

```powershell
dotnet run --project csharp/SensorMonitor.EndToEnd
dotnet test csharp/SensorMonitor.slnx --filter EndToEndDrillTests
```

Writes machine-readable drill evidence to `docs/x1_drill_evidence.json`.

## Summary of the Five Verified Drills

| Drill | Scenario | Verified Components & Outcome |
|---|---|---|
| **1** | Normal multi-pump stream & `O(log n)` query | Validates 900 MQTT JSON messages across `pump1..pump3`, wraps `CircularBuffer` (`capacity=120`), and confirms `SensorChannel` `SegmentTree` `Max/Min/Sum` match `O(n)` linear scan exactly. |
| **2** | Four-type fault injection, alerting & persistence | Replays `point`, `contextual`, `collective`, and `multivariate` fault windows, fires `D10` cooldown alerts into `D7` `AlertHistory` and `D11` SQLite (`ALERT` + `PREDICTION`), closes all DB pools, and confirms rows survive restart. |
| **3** | Graceful degradation — stop Python ML | Simulates FastAPI outage: `N8` transitions `Closed -> Open` after 3 failures, `IsMlServiceOnline` flips `false`, fast-tier threshold alerts continue firing, windows queue in `BoundedInferenceQueue`, and upon recovery `HalfOpen -> Closed` drains all queued windows. |
| **4** | Sensor disconnect & 3D/2D fallback readiness | Silences `pump3` past timeout: `D10` transitions `pump3` to `SensorOffline` (grey in 3D view), raises critical `SensorOffline` alert, `N4` `SensorLivenessMonitor` concurs, and `models3d/pumps.glb` exposes `pump1`, `pump2`, `pump3`. |
| **5** | `N5` application-level reliable TCP | Streams framed packets over loopback TCP with 2 simulated ACK drops; verifies CRC-32 framing, 2 sender retransmissions, 2 receiver duplicate suppressions, and exact once-per-sequence delivery. |
