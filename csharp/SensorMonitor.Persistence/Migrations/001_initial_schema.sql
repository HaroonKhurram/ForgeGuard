-- D11 migration 001: initial ForgeGuard relational schema (SQLite).
-- Six agreed entities: APP_USER, MACHINE, SENSOR, THRESHOLD, ALERT, PREDICTION.
-- All timestamps are UTC ISO-8601 strings (DateTimeOffset "O" format).

CREATE TABLE IF NOT EXISTS APP_USER (
    user_id         INTEGER PRIMARY KEY AUTOINCREMENT,
    username        TEXT    NOT NULL UNIQUE COLLATE NOCASE,
    display_name    TEXT    NOT NULL,
    role            TEXT    NOT NULL CHECK (role IN ('Admin', 'Operator', 'Maintenance Engineer')),
    password_hash   TEXT    NOT NULL,
    created_at_utc  TEXT    NOT NULL
);

CREATE TABLE IF NOT EXISTS MACHINE (
    machine_id      TEXT    PRIMARY KEY,
    display_name    TEXT    NOT NULL,
    line_name       TEXT    NOT NULL,
    status          TEXT    NOT NULL DEFAULT 'Normal'
                    CHECK (status IN ('Normal', 'Warning', 'Critical', 'SensorOffline')),
    last_seen_utc   TEXT
);

CREATE TABLE IF NOT EXISTS SENSOR (
    sensor_id       INTEGER PRIMARY KEY AUTOINCREMENT,
    machine_id      TEXT    NOT NULL REFERENCES MACHINE(machine_id) ON DELETE CASCADE,
    sensor_type     TEXT    NOT NULL,
    unit            TEXT    NOT NULL,
    mqtt_topic      TEXT    NOT NULL DEFAULT '',
    status          TEXT    NOT NULL DEFAULT 'online' CHECK (status IN ('online', 'offline')),
    UNIQUE (machine_id, sensor_type)
);

CREATE TABLE IF NOT EXISTS THRESHOLD (
    threshold_id     INTEGER PRIMARY KEY AUTOINCREMENT,
    sensor_id        INTEGER NOT NULL UNIQUE REFERENCES SENSOR(sensor_id) ON DELETE CASCADE,
    warning_limit    REAL    NOT NULL,
    critical_limit   REAL    NOT NULL,
    cooldown_seconds INTEGER NOT NULL CHECK (cooldown_seconds >= 0),
    updated_at_utc   TEXT    NOT NULL,
    CHECK (critical_limit >= warning_limit)
);

CREATE TABLE IF NOT EXISTS ALERT (
    alert_id                TEXT    PRIMARY KEY,
    machine_id              TEXT    NOT NULL REFERENCES MACHINE(machine_id) ON DELETE CASCADE,
    sensor_id               INTEGER REFERENCES SENSOR(sensor_id) ON DELETE SET NULL,
    category                TEXT    NOT NULL
                            CHECK (category IN ('Threshold', 'DeepAnomaly', 'FailureRisk', 'SensorOffline')),
    severity                TEXT    NOT NULL CHECK (severity IN ('Info', 'Warning', 'Critical')),
    message                 TEXT    NOT NULL,
    observed_value          REAL,
    threshold_value         REAL,
    created_at_utc          TEXT    NOT NULL,
    acknowledged_by_user_id INTEGER REFERENCES APP_USER(user_id) ON DELETE SET NULL,
    acknowledged_at_utc     TEXT
);

CREATE INDEX IF NOT EXISTS IX_ALERT_machine_time ON ALERT (machine_id, created_at_utc DESC);
CREATE INDEX IF NOT EXISTS IX_ALERT_severity     ON ALERT (severity);

CREATE TABLE IF NOT EXISTS PREDICTION (
    prediction_id     INTEGER PRIMARY KEY AUTOINCREMENT,
    machine_id        TEXT    NOT NULL REFERENCES MACHINE(machine_id) ON DELETE CASCADE,
    window_start_utc  TEXT    NOT NULL,
    window_end_utc    TEXT    NOT NULL,
    score             REAL    NOT NULL,
    is_anomaly        INTEGER NOT NULL CHECK (is_anomaly IN (0, 1)),
    model_version     TEXT    NOT NULL,
    risk_level        TEXT    NOT NULL DEFAULT 'Normal'
                      CHECK (risk_level IN ('Normal', 'Warning', 'Critical')),
    created_at_utc    TEXT    NOT NULL,
    CHECK (window_end_utc >= window_start_utc)
);

CREATE INDEX IF NOT EXISTS IX_PREDICTION_machine_time ON PREDICTION (machine_id, created_at_utc DESC);
