# D11 — Relational Persistence (SQLite)

Owner: **Amaan Mohsin** (Milestone 4, 2%)

Persists the six agreed ForgeGuard entities so alerts, predictions and configuration
survive an application restart.

## Engine choice

**SQLite** via `Microsoft.Data.Sqlite` (single file, zero install, works on every team
laptop and in CI). The default file is `data/forgeguard.db` (git-ignored); override with the
`FORGEGUARD_DB` environment variable.

## Schema (migration `001_initial_schema.sql`)

| Table | Key | Purpose |
|---|---|---|
| `APP_USER` | `user_id` | Dashboard users; role `Admin`/`Operator`/`Viewer`; PBKDF2-SHA256 password hash (never plain text) |
| `MACHINE` | `machine_id` (`pump1`..`pump3`) | Display name, line, current status (`Normal`/`Warning`/`Critical`/`SensorOffline`), last seen |
| `SENSOR` | `sensor_id` | One row per machine + sensor type (`vibration` m/s², `temp` °C); unique `(machine_id, sensor_type)` |
| `THRESHOLD` | `threshold_id` | One row per sensor: warning / critical limit, cooldown seconds; `CHECK critical >= warning` |
| `ALERT` | `alert_id` (GUID) | Category, severity, message, observed / threshold value, created time, optional acknowledgement by a user |
| `PREDICTION` | `prediction_id` | ML window result: window start/end, score, is_anomaly, model_version |

```mermaid
erDiagram
    MACHINE ||--o{ SENSOR : has
    SENSOR ||--o| THRESHOLD : configured_by
    MACHINE ||--o{ ALERT : raises
    SENSOR |o--o{ ALERT : about
    APP_USER |o--o{ ALERT : acknowledges
    MACHINE ||--o{ PREDICTION : scored_by
```

* Foreign keys are enforced (`PRAGMA foreign_keys = ON`), with indexes on
  `ALERT(machine_id, created_at_utc)` and `PREDICTION(machine_id, created_at_utc)`.
* Timestamps are stored as UTC ISO-8601 strings, so string order = time order.
* All SQL is parameterised (tested against SQL-injection input).

## Migrations

`ForgeGuardDatabase.Migrate()` runs every embedded `Migrations/NNN_name.sql` that is not yet
listed in `SCHEMA_VERSION`, each inside a transaction. Call it on every start; it is idempotent.
To change the schema, add `002_<change>.sql` — never edit an applied migration.

## Mapping to D10 / D7 / I6 / I8

| Source | Persisted as |
|---|---|
| D10 `MachineOperationalState` | `MACHINE.status` (same names) |
| D10 `AlertEvent` (`AlertCategory`, `AlertSeverity`) | `ALERT` row (same enum names as text) |
| D10 `SensorThresholdConfig` | `THRESHOLD` (+ `SENSOR`) |
| D7 `AlertHistory.Query(machine, severity)` | `ForgeGuardRepository.QueryAlerts(machineId, minSeverity, sinceUtc)` — same filters, but durable |
| I6/I8 `{ score, is_anomaly, model_version }` | `PREDICTION` row |

## Restart demonstration

```powershell
dotnet run --project csharp/SensorMonitor.Persistence.Demo -- reset
dotnet run --project csharp/SensorMonitor.Persistence.Demo -- write
dotnet run --project csharp/SensorMonitor.Persistence.Demo -- show
```

`write` and `show` are two separate processes. `show` prints the alert, prediction, machine
status and user stored by `write`, proving the data survived the restart. The automated test
`Data_SurvivesApplicationRestart` does the same inside the test suite.

## Tests

`csharp/SensorMonitor.Tests/Persistence/ForgeGuardPersistenceTests.cs` — schema creation and
idempotent migration, restart survival, seeding, password hashing, unique users, threshold
validation and upsert, foreign keys, alert filters / duplicates / acknowledgement, prediction
round-trip and SQL-injection safety.
