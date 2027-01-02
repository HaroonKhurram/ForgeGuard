# ForgeGuard SRS v3 Compliance Report

**Branch:** `feat/srs-full-compliance` (branched from `demo`, local only; `main` and `demo` untouched)

---

## 1. Functional & Non-Functional Traceability (`FR-01`–`FR-10`, `NFR 3.4.1`–`3.4.7`)

| ID | Status | Exact File Path | Automated / Live Evidence |
|---|---|---|---|
| **FR-01** | **Verified** | `csharp/SensorMonitor.Web/Auth/JwtAuth.cs`, `csharp/SensorMonitor.Web/Program.cs`, `csharp/SensorMonitor.Persistence/ForgeGuardRepository.cs`, `dashboard/src/components/LoginView.jsx`, `dashboard/src/components/AdminPanel.jsx` | `JwtTokenService` unit test (`SrsComplianceTests`); live `BAD_LOGIN=401`, `UNAUTH_HUB=401`, `OP_ON_USERS=403`, `ENG_ON_QUERY=403`, `ADM_ON_ALERTS=403`, `ADM_USERS_COUNT=3`. |
| **FR-02** | **Verified** | `broker/mosquitto.conf`, `csharp/SensorMonitor.Ingest/MqttSubscriber.cs`, `csharp/SensorMonitor.Ingest/Program.cs`, `csharp/SensorMonitor.Ingest/Validation/MessageValidator.cs` | Unauth MQTT publish rejected (`UNAUTH_MQTT_EXIT=5`); QoS 1 duplicate timestamp dropped (`DEDUP_COUNT=1`); auto-reconnect on disconnect. |
| **FR-03** | **Verified** | `csharp/SensorMonitor.Core/Buffer/CircularBuffer.cs`, `csharp/SensorMonitor.Core/SegmentTree/SegmentTree.cs`, `csharp/SensorMonitor.Core/Channels/SensorChannel.cs` | Covered by `SensorChannelTests`, `SegmentTreeTests` (`292/292` C# tests pass) and live `WindowQueryService`. |
| **FR-04** | **Verified** | `csharp/SensorMonitor.Web/Services/WindowQueryService.cs`, `csharp/SensorMonitor.Web/Program.cs`, `dashboard/src/components/WindowQueryPanel.jsx`, `dashboard/src/components/InspectPanel.jsx` | Live `GET /api/query/window` on 60s/300s/1800s buffers (`matchesLinearScan: true`), `statsClient` unit tests (`appFeatures.test.js`). |
| **FR-05** | **Verified** | `csharp/SensorMonitor.Core/Alerting/MachineAlertCoordinator.cs`, `csharp/SensorMonitor.Web/Services/TelemetryPipelineService.cs`, `csharp/SensorMonitor.Web/Program.cs`, `dashboard/src/components/AdminPanel.jsx` | Admin `PUT /api/thresholds/{sensorId}` reloads live coordinator; next high reading persists `Threshold` alert (`THRESHOLD_ALERTS=1`); deleted threshold emits 0 alerts (`SrsComplianceTests`). |
| **FR-06** | **Verified** | `ml-service/main.py`, `ml-service/lstm/inference.py`, `csharp/SensorMonitor.Core/Alerting/RiskTracker.cs`, `csharp/SensorMonitor.Web/Services/TelemetryPipelineService.cs` | `ml-service` defaults to `lstm-ae-v1` (`seq_len=30`); warm `/score` 8–21 ms; `RiskTrackerTests` verifies Table 4.1 (no direct `Critical -> Normal`); live `PREDICTION` rows persisted (`predictions=8`). |
| **FR-07** | **Verified** | `simulator/replay_publisher.py` (`will_set`), `csharp/SensorMonitor.Ingest/MqttSubscriber.cs` (`ParseStatusPayload`), `csharp/SensorMonitor.Web/Services/TelemetryPipelineService.cs` (`HandleStatusAsync`) | Live force-kill of `--device pump3` publisher triggered Mosquitto LWT: `PUMP3_AFTER_LWT: status=SensorOffline lwt_alerts=1`, then restart restored `PUMP3_RECONNECTED: status=Normal`. `SensorLivenessMonitor` kept diagnostic-only. |
| **FR-08** | **Verified (Code & Build)** | `dashboard/src/App.jsx`, `dashboard/src/components/LiveSeriesChart.jsx`, `dashboard/src/components/WindowQueryPanel.jsx`, `dashboard/src/components/DigitalTwin.jsx`, `dashboard/src/styles.css` | Unified React dashboard with SignalR live stream, D9 live SVG chart beside Segment Tree query panel, `Disconnected` / `ML Service` badges, `19/19` Vitest tests, `vite build` exit 0. |
| **FR-09** | **Verified** | `csharp/SensorMonitor.Persistence/ForgeGuardRepository.cs` (`QueryAlertsFiltered`), `csharp/SensorMonitor.Web/Program.cs` (`/api/alerts`), `dashboard/src/components/AlertHistoryView.jsx` | `SrsComplianceTests` verifies all 4 categories + newest-first + time range; `appFeatures.test.js` verifies `503` error surfacing vs `"No alerts found"`. |
| **FR-10** | **Verified** | `csharp/SensorMonitor.Core/Resilience/InferenceCircuitBreaker.cs`, `BoundedInferenceQueue.cs`, `csharp/SensorMonitor.Web/Services/TelemetryPipelineService.cs` | Live kill-FastAPI drill transitioned `circuit=Open`, `online=False`, `queued=5`, and upon restart drained queued windows FIFO and persisted `predictions=8`. |
| **NFR 3.4.1** | **Verified** | `csharp/SensorMonitor.Web/Services/WindowQueryService.cs` | Live HTTP timings: 60s (`3 ms`, `18 µs` tree), 300s (`1 ms`, `15.6 µs` tree), 1800s (`1 ms`, `8.6 µs` tree) — all < 100 ms. |
| **NFR 3.4.2** | **Verified** | `TelemetryPipelineService.cs`, `InferenceCircuitBreaker.cs` | Fast-tier ingestion, window queries, and threshold alerts continued uninterrupted while FastAPI was stopped. |
| **NFR 3.4.3** | **Verified** | `MqttSubscriber.cs` (QoS 1), `MessageValidator.cs`, `TelemetryPipelineService.cs` | Duplicate MQTT publish yielded `DEDUP_COUNT=1`; failed ML calls never fabricated scores. |
| **NFR 3.4.4** | **Verified** | `csharp/SensorMonitor.Tests/`, `ml-service/`, `simulator/`, `dashboard/tests/` | `292/292` C#, `37/37` Python, `19/19` React tests passing. |
| **NFR 3.4.5** | **Code Verified** | `dashboard/src/styles.css` | Responsive `@media (max-width: 640px)` rules and wrapping grids added; manual Chrome check at `390×844` listed below. |
| **NFR 3.4.6** | **Verified** | `broker/mosquitto.conf`, `JwtAuth.cs`, `Program.cs` | Broker rejects unauth (`exit 5`); HTTP/SignalR enforce JWT + RBAC (`401`/`403`). TLS documented as deployment recommendation. |
| **NFR 3.4.7** | **Verified** | `SensorChannel.cs`, `WindowQueryService.cs` | Live 6-pump test (`pump1`–`pump6`): `6_PUMPS_QUERY: http_ms=1 seg_us=10.8 web_mem_mb=97.8`. |

---

## 2. Kept vs. Removed / Gated Extra Functionalities
- **Kept:** Read-only 3D Digital Twin (`M1`–`M6`, gated behind `FR-01` login), Custom TCP (`N5`), 5 sorting algorithms (`D5`), Window statistics (`D6`), Empirical DSA benchmarks (`D8`), QoS/Wireshark captures (`N6`), IsolationForest/I7 evaluation scripts, `X1` drills, `AlertHistory` linked list (`D7`), `send-test-data.ps1`.
- **Removed / Gated:**
  - Demo Mode gated strictly behind `?demo=1` or `VITE_ENABLE_DEMO=true` (off by default).
  - `SensorLivenessMonitor` demoted to diagnostic-only (no offline alerts or status flips).
  - `IsolationForest` gated behind `MODEL_BACKEND=iforest` (`lstm-ae-v1` is default).
  - `'Viewer'` role renamed to `'Maintenance Engineer'` across schema, repo, seed, and tests.
  - `wwwroot/query.html` replaced with redirect notice to unified React dashboard.
  - Anonymous access removed from all data/query/alert/threshold/user/SignalR endpoints.

---

## 3. Automated Test & Build Results
- **C# (`dotnet build` + `dotnet test`):** `BUILD_EXIT=0` (`0 Warning(s), 0 Error(s)`), `TEST_EXIT=0` (**292 passed, 0 failed, 0 skipped**).
- **Python (`pytest simulator/ ml-service/ -v`):** `PYTEST_EXIT=0` (**37 passed** across simulator, replay + LWT, I4 features, I6 LSTM phase 1 & 2, I7 evaluation, I8 FastAPI `lstm-ae-v1`).
- **Frontend (`npm test` + `npm run build`):** `NPM_TEST_EXIT=0` (**19 passed** across 5 files), `NPM_BUILD_EXIT=0`.

---

## 4. Local Demo Seed Accounts
- **Operator:** `operator@forgeguard.local` / `Operator@123!` (override via `SEED_OPERATOR_PASSWORD`)
- **Maintenance Engineer:** `engineer@forgeguard.local` / `Engineer@123!` (override via `SEED_ENGINEER_PASSWORD`)
- **Admin:** `admin@forgeguard.local` / `Admin@123!` (override via `SEED_ADMIN_PASSWORD`)

---

## 5. Manual Human-Eye Verification Checklist
*(Chrome DevTools remote debugging was unavailable in this session, so verify these visually after running `.\start-forgeguard.ps1`.)*
1. Open `http://127.0.0.1:5173` → confirm Sign-In screen appears first with zero demo dropdowns or telemetry visible.
2. Sign in as **Operator** → confirm 3D pumps spin/shake smoothly (`?fps`), live chart updates beside Segment Tree query panel, and clicking `pump1` displays live stats.
3. Resize Chrome DevTools to **`390×844`** mobile viewport → confirm no horizontal scrollbar and all buttons/tables remain usable.
4. Sign in as **Maintenance Engineer** → confirm **Alert History** filters by machine, all 4 alert types, and date-time range.
5. Sign in as **Admin** → confirm **Manage Users** and **Configure Thresholds** work without access to live telemetry.
