using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SensorMonitor.Persistence;

/// <summary>
/// D11: data access for the six agreed ForgeGuard entities.
/// Uses parameterised SQL only (no string concatenation of values) to prevent SQL injection.
/// Every method opens a short-lived connection, so the repository is safe to share across threads.
/// </summary>
public sealed class ForgeGuardRepository
{
    private readonly ForgeGuardDatabase _db;

    public ForgeGuardRepository(ForgeGuardDatabase database)
    {
        _db = database ?? throw new ArgumentNullException(nameof(database));
    }

    // ------------------------------------------------------------------ APP_USER

    public long CreateUser(string username, string displayName, string role, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);

        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "INSERT INTO APP_USER (username, display_name, role, password_hash, created_at_utc) " +
            "VALUES ($u, $d, $r, $p, $t); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$u", username.Trim());
        cmd.Parameters.AddWithValue("$d", displayName.Trim());
        cmd.Parameters.AddWithValue("$r", role);
        cmd.Parameters.AddWithValue("$p", PasswordHasher.Hash(password));
        cmd.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public AppUserRecord? GetUser(string username)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT user_id, username, display_name, role, password_hash, created_at_utc " +
            "FROM APP_USER WHERE username = $u;";
        cmd.Parameters.AddWithValue("$u", username);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new AppUserRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
            r.GetString(4), ParseIso(r.GetString(5)));
    }

    /// <summary>Returns the user when the password is correct, otherwise null.</summary>
    public AppUserRecord? Authenticate(string username, string password)
    {
        var user = GetUser(username);
        return user is not null && PasswordHasher.Verify(password, user.PasswordHash) ? user : null;
    }

    public AppUserRecord? GetUserById(long userId)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT user_id, username, display_name, role, password_hash, created_at_utc " +
            "FROM APP_USER WHERE user_id = $id;";
        cmd.Parameters.AddWithValue("$id", userId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new AppUserRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
            r.GetString(4), ParseIso(r.GetString(5)));
    }

    public IReadOnlyList<AppUserRecord> ListUsers()
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT user_id, username, display_name, role, password_hash, created_at_utc " +
            "FROM APP_USER ORDER BY user_id;";
        using var r = cmd.ExecuteReader();
        var list = new List<AppUserRecord>();
        while (r.Read())
        {
            list.Add(new AppUserRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetString(4), ParseIso(r.GetString(5))));
        }
        return list;
    }

    public bool UpdateUser(long userId, string displayName, string role, string? newPassword = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        if (string.IsNullOrWhiteSpace(newPassword))
        {
            cmd.CommandText = "UPDATE APP_USER SET display_name = $d, role = $r WHERE user_id = $id;";
        }
        else
        {
            cmd.CommandText = "UPDATE APP_USER SET display_name = $d, role = $r, password_hash = $p WHERE user_id = $id;";
            cmd.Parameters.AddWithValue("$p", PasswordHasher.Hash(newPassword));
        }
        cmd.Parameters.AddWithValue("$d", displayName.Trim());
        cmd.Parameters.AddWithValue("$r", role);
        cmd.Parameters.AddWithValue("$id", userId);
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool DeleteUser(long userId)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM APP_USER WHERE user_id = $id;";
        cmd.Parameters.AddWithValue("$id", userId);
        return cmd.ExecuteNonQuery() == 1;
    }

    // ------------------------------------------------------------------ MACHINE

    /// <summary>Insert or update a machine (upsert by machine_id).</summary>
    public void UpsertMachine(MachineEntity m)
    {
        ArgumentNullException.ThrowIfNull(m);
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "INSERT INTO MACHINE (machine_id, display_name, line_name, status, last_seen_utc) " +
            "VALUES ($id, $name, $line, $status, $seen) " +
            "ON CONFLICT(machine_id) DO UPDATE SET display_name = excluded.display_name, " +
            "line_name = excluded.line_name, status = excluded.status, last_seen_utc = excluded.last_seen_utc;";
        cmd.Parameters.AddWithValue("$id", m.MachineId);
        cmd.Parameters.AddWithValue("$name", m.DisplayName);
        cmd.Parameters.AddWithValue("$line", m.LineName);
        cmd.Parameters.AddWithValue("$status", m.Status);
        cmd.Parameters.AddWithValue("$seen", (object?)IsoOrNull(m.LastSeenUtc) ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public bool UpdateMachineStatus(string machineId, string status, DateTimeOffset seenUtc)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE MACHINE SET status = $s, last_seen_utc = $t WHERE machine_id = $id;";
        cmd.Parameters.AddWithValue("$s", status);
        cmd.Parameters.AddWithValue("$t", Iso(seenUtc));
        cmd.Parameters.AddWithValue("$id", machineId);
        return cmd.ExecuteNonQuery() == 1;
    }

    public MachineEntity? GetMachine(string machineId)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT machine_id, display_name, line_name, status, last_seen_utc FROM MACHINE WHERE machine_id = $id;";
        cmd.Parameters.AddWithValue("$id", machineId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadMachine(r) : null;
    }

    public IReadOnlyList<MachineEntity> ListMachines()
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT machine_id, display_name, line_name, status, last_seen_utc FROM MACHINE ORDER BY machine_id;";
        using var r = cmd.ExecuteReader();
        var list = new List<MachineEntity>();
        while (r.Read()) list.Add(ReadMachine(r));
        return list;
    }

    // ------------------------------------------------------------------ SENSOR

    /// <summary>Adds a sensor (or returns the existing id for the same machine + type).</summary>
    public long EnsureSensor(string machineId, string sensorType, string unit, string mqttTopic = "")
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "INSERT INTO SENSOR (machine_id, sensor_type, unit, mqtt_topic) VALUES ($m, $t, $u, $top) " +
            "ON CONFLICT(machine_id, sensor_type) DO UPDATE SET unit = excluded.unit, " +
            "mqtt_topic = CASE WHEN excluded.mqtt_topic <> '' THEN excluded.mqtt_topic ELSE SENSOR.mqtt_topic END; " +
            "SELECT sensor_id FROM SENSOR WHERE machine_id = $m AND sensor_type = $t;";
        cmd.Parameters.AddWithValue("$m", machineId);
        cmd.Parameters.AddWithValue("$t", sensorType);
        cmd.Parameters.AddWithValue("$u", unit);
        cmd.Parameters.AddWithValue("$top", mqttTopic ?? string.Empty);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<SensorEntity> ListSensors(string? machineId = null)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT sensor_id, machine_id, sensor_type, unit, mqtt_topic, status FROM SENSOR " +
            "WHERE ($m IS NULL OR machine_id = $m) ORDER BY machine_id, sensor_type;";
        cmd.Parameters.AddWithValue("$m", (object?)machineId ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        var list = new List<SensorEntity>();
        while (r.Read())
            list.Add(new SensorEntity(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));
        return list;
    }

    public int UpdateAllMachineSensorsStatus(string machineId, string status)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE SENSOR SET status = $s WHERE machine_id = $m;";
        cmd.Parameters.AddWithValue("$s", status);
        cmd.Parameters.AddWithValue("$m", machineId);
        return cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ THRESHOLD

    /// <summary>Insert or update the single threshold row for a sensor.</summary>
    public void UpsertThreshold(long sensorId, double warningLimit, double criticalLimit, int cooldownSeconds)
    {
        if (criticalLimit < warningLimit)
            throw new ArgumentException("Critical limit must be greater than or equal to the warning limit.");

        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "INSERT INTO THRESHOLD (sensor_id, warning_limit, critical_limit, cooldown_seconds, updated_at_utc) " +
            "VALUES ($s, $w, $c, $cd, $t) " +
            "ON CONFLICT(sensor_id) DO UPDATE SET warning_limit = excluded.warning_limit, " +
            "critical_limit = excluded.critical_limit, cooldown_seconds = excluded.cooldown_seconds, " +
            "updated_at_utc = excluded.updated_at_utc;";
        cmd.Parameters.AddWithValue("$s", sensorId);
        cmd.Parameters.AddWithValue("$w", warningLimit);
        cmd.Parameters.AddWithValue("$c", criticalLimit);
        cmd.Parameters.AddWithValue("$cd", cooldownSeconds);
        cmd.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow));
        cmd.ExecuteNonQuery();
    }

    public ThresholdEntity? GetThreshold(long sensorId)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT threshold_id, sensor_id, warning_limit, critical_limit, cooldown_seconds, updated_at_utc " +
            "FROM THRESHOLD WHERE sensor_id = $s;";
        cmd.Parameters.AddWithValue("$s", sensorId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new ThresholdEntity(r.GetInt64(0), r.GetInt64(1), r.GetDouble(2), r.GetDouble(3),
            r.GetInt32(4), ParseIso(r.GetString(5)));
    }

    public IReadOnlyList<ThresholdView> ListThresholdsWithSensors()
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT COALESCE(t.threshold_id, 0), s.sensor_id, s.machine_id, s.sensor_type, s.unit, " +
            "s.mqtt_topic, s.status, COALESCE(t.warning_limit, -1), COALESCE(t.critical_limit, -1), " +
            "COALESCE(t.cooldown_seconds, 30), COALESCE(t.updated_at_utc, '') " +
            "FROM SENSOR s LEFT JOIN THRESHOLD t ON t.sensor_id = s.sensor_id " +
            "ORDER BY s.machine_id, s.sensor_type;";
        using var r = cmd.ExecuteReader();
        var list = new List<ThresholdView>();
        while (r.Read())
        {
            string updatedStr = r.GetString(10);
            list.Add(new ThresholdView(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                r.GetString(6),
                r.GetDouble(7),
                r.GetDouble(8),
                r.GetInt32(9),
                string.IsNullOrEmpty(updatedStr) ? DateTimeOffset.MinValue : ParseIso(updatedStr)));
        }
        return list;
    }

    public bool DeleteThreshold(long sensorId)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM THRESHOLD WHERE sensor_id = $s;";
        cmd.Parameters.AddWithValue("$s", sensorId);
        return cmd.ExecuteNonQuery() >= 1;
    }

    // ------------------------------------------------------------------ ALERT

    /// <summary>Stores an alert. Inserting the same alert_id twice is ignored (idempotent).</summary>
    public bool InsertAlert(AlertEntity a)
    {
        ArgumentNullException.ThrowIfNull(a);
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "INSERT OR IGNORE INTO ALERT (alert_id, machine_id, sensor_id, category, severity, message, " +
            "observed_value, threshold_value, created_at_utc, acknowledged_by_user_id, acknowledged_at_utc) " +
            "VALUES ($id, $m, $s, $cat, $sev, $msg, $obs, $thr, $t, $ackU, $ackT);";
        cmd.Parameters.AddWithValue("$id", a.AlertId.ToString());
        cmd.Parameters.AddWithValue("$m", a.MachineId);
        cmd.Parameters.AddWithValue("$s", (object?)a.SensorId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cat", a.Category);
        cmd.Parameters.AddWithValue("$sev", a.Severity);
        cmd.Parameters.AddWithValue("$msg", a.Message);
        cmd.Parameters.AddWithValue("$obs", (object?)a.ObservedValue ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$thr", (object?)a.ThresholdValue ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", Iso(a.CreatedAtUtc));
        cmd.Parameters.AddWithValue("$ackU", (object?)a.AcknowledgedByUserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ackT", (object?)IsoOrNull(a.AcknowledgedAtUtc) ?? DBNull.Value);
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool AcknowledgeAlert(Guid alertId, long userId, DateTimeOffset whenUtc)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "UPDATE ALERT SET acknowledged_by_user_id = $u, acknowledged_at_utc = $t " +
            "WHERE alert_id = $id AND acknowledged_at_utc IS NULL;";
        cmd.Parameters.AddWithValue("$u", userId);
        cmd.Parameters.AddWithValue("$t", Iso(whenUtc));
        cmd.Parameters.AddWithValue("$id", alertId.ToString());
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>
    /// Newest-first alert query with optional machine / minimum severity / time filters
    /// (same filters as D7's in-memory AlertHistory, but surviving restarts).
    /// </summary>
    public IReadOnlyList<AlertEntity> QueryAlerts(
        string? machineId = null,
        string? minSeverity = null,
        DateTimeOffset? sinceUtc = null,
        int limit = 100)
    {
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));

        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT alert_id, machine_id, sensor_id, category, severity, message, observed_value, " +
            "threshold_value, created_at_utc, acknowledged_by_user_id, acknowledged_at_utc FROM ALERT " +
            "WHERE ($m IS NULL OR machine_id = $m COLLATE NOCASE) " +
            "AND ($rank IS NULL OR (CASE severity WHEN 'Info' THEN 0 WHEN 'Warning' THEN 1 ELSE 2 END) >= $rank) " +
            "AND ($since IS NULL OR created_at_utc >= $since) " +
            "ORDER BY created_at_utc DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$m", (object?)machineId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rank", minSeverity is null ? DBNull.Value : SeverityRank(minSeverity));
        cmd.Parameters.AddWithValue("$since", (object?)IsoOrNull(sinceUtc) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$limit", limit);

        using var r = cmd.ExecuteReader();
        var list = new List<AlertEntity>();
        while (r.Read())
        {
            list.Add(new AlertEntity(
                Guid.Parse(r.GetString(0)),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetInt64(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                r.IsDBNull(6) ? null : r.GetDouble(6),
                r.IsDBNull(7) ? null : r.GetDouble(7),
                ParseIso(r.GetString(8)),
                r.IsDBNull(9) ? null : r.GetInt64(9),
                r.IsDBNull(10) ? null : ParseIso(r.GetString(10))));
        }
        return list;
    }

    public IReadOnlyList<AlertEntity> QueryAlertsFiltered(
        string? machineId = null,
        string? category = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        int limit = 200)
    {
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));

        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT alert_id, machine_id, sensor_id, category, severity, message, observed_value, " +
            "threshold_value, created_at_utc, acknowledged_by_user_id, acknowledged_at_utc FROM ALERT " +
            "WHERE ($m IS NULL OR machine_id = $m COLLATE NOCASE) " +
            "AND ($cat IS NULL OR category = $cat COLLATE NOCASE) " +
            "AND ($from IS NULL OR created_at_utc >= $from) " +
            "AND ($to IS NULL OR created_at_utc <= $to) " +
            "ORDER BY created_at_utc DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$m", (object?)machineId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cat", (object?)category ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$from", (object?)IsoOrNull(fromUtc) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$to", (object?)IsoOrNull(toUtc) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$limit", limit);

        using var r = cmd.ExecuteReader();
        var list = new List<AlertEntity>();
        while (r.Read())
        {
            list.Add(new AlertEntity(
                Guid.Parse(r.GetString(0)),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetInt64(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                r.IsDBNull(6) ? null : r.GetDouble(6),
                r.IsDBNull(7) ? null : r.GetDouble(7),
                ParseIso(r.GetString(8)),
                r.IsDBNull(9) ? null : r.GetInt64(9),
                r.IsDBNull(10) ? null : ParseIso(r.GetString(10))));
        }
        return list;
    }

    // ------------------------------------------------------------------ PREDICTION

    public long InsertPrediction(
        string machineId, DateTimeOffset windowStartUtc, DateTimeOffset windowEndUtc,
        double score, bool isAnomaly, string modelVersion, string riskLevel = "Normal")
    {
        if (windowEndUtc < windowStartUtc)
            throw new ArgumentException("Window end must not be before window start.");

        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "INSERT INTO PREDICTION (machine_id, window_start_utc, window_end_utc, score, is_anomaly, " +
            "model_version, risk_level, created_at_utc) VALUES ($m, $ws, $we, $s, $a, $v, $rl, $t); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$m", machineId);
        cmd.Parameters.AddWithValue("$ws", Iso(windowStartUtc));
        cmd.Parameters.AddWithValue("$we", Iso(windowEndUtc));
        cmd.Parameters.AddWithValue("$s", score);
        cmd.Parameters.AddWithValue("$a", isAnomaly ? 1 : 0);
        cmd.Parameters.AddWithValue("$v", modelVersion);
        cmd.Parameters.AddWithValue("$rl", riskLevel);
        cmd.Parameters.AddWithValue("$t", Iso(DateTimeOffset.UtcNow));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<PredictionEntity> RecentPredictions(string machineId, int limit = 50)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT prediction_id, machine_id, window_start_utc, window_end_utc, score, is_anomaly, " +
            "model_version, created_at_utc, risk_level FROM PREDICTION WHERE machine_id = $m " +
            "ORDER BY window_end_utc DESC, prediction_id DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$m", machineId);
        cmd.Parameters.AddWithValue("$limit", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<PredictionEntity>();
        while (r.Read())
        {
            list.Add(new PredictionEntity(r.GetInt64(0), r.GetString(1), ParseIso(r.GetString(2)),
                ParseIso(r.GetString(3)), r.GetDouble(4), r.GetInt64(5) == 1, r.GetString(6),
                ParseIso(r.GetString(7)), r.GetString(8)));
        }
        return list;
    }

    public IReadOnlyList<PredictionEntity> RecentPredictionsAll(string? machineId = null, int limit = 100)
    {
        using var c = _db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "SELECT prediction_id, machine_id, window_start_utc, window_end_utc, score, is_anomaly, " +
            "model_version, created_at_utc, risk_level FROM PREDICTION " +
            "WHERE ($m IS NULL OR machine_id = $m COLLATE NOCASE) " +
            "ORDER BY window_end_utc DESC, prediction_id DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$m", (object?)machineId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$limit", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<PredictionEntity>();
        while (r.Read())
        {
            list.Add(new PredictionEntity(r.GetInt64(0), r.GetString(1), ParseIso(r.GetString(2)),
                ParseIso(r.GetString(3)), r.GetDouble(4), r.GetInt64(5) == 1, r.GetString(6),
                ParseIso(r.GetString(7)), r.GetString(8)));
        }
        return list;
    }

    // ------------------------------------------------------------------ helpers

    public TableCounts CountRows()
    {
        using var c = _db.OpenConnection();
        long Count(string table)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {table};"; // table names are constants below
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        return new TableCounts(Count("APP_USER"), Count("MACHINE"), Count("SENSOR"),
            Count("THRESHOLD"), Count("ALERT"), Count("PREDICTION"));
    }

    private static MachineEntity ReadMachine(SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
            r.IsDBNull(4) ? null : ParseIso(r.GetString(4)));

    private static int SeverityRank(string severity) => severity switch
    {
        AlertSeverities.Info => 0,
        AlertSeverities.Warning => 1,
        AlertSeverities.Critical => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(severity), $"Unknown severity '{severity}'."),
    };

    private static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string? IsoOrNull(DateTimeOffset? t) => t is null ? null : Iso(t.Value);

    private static DateTimeOffset ParseIso(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
