using System.Reflection;
using Microsoft.Data.Sqlite;

namespace SensorMonitor.Persistence;

/// <summary>
/// D11: owns the SQLite database file and applies versioned SQL migrations.
/// Each migration runs once inside a transaction and is recorded in SCHEMA_VERSION,
/// so calling <see cref="Migrate"/> on every application start is safe (idempotent).
/// </summary>
public sealed class ForgeGuardDatabase
{
    public string ConnectionString { get; }
    public string DatabasePath { get; }

    public ForgeGuardDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);

        string? dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false,
        }.ToString();
    }

    /// <summary>Opens a new connection with foreign keys enforced.</summary>
    public static bool IsDatabaseUnavailable(Exception ex) =>
        ex is SqliteException or IOException;

    public SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    /// <summary>Applies all pending embedded migrations. Returns the number applied.</summary>
    public int Migrate()
    {
        using var connection = OpenConnection();

        using (var create = connection.CreateCommand())
        {
            create.CommandText =
                "CREATE TABLE IF NOT EXISTS SCHEMA_VERSION (" +
                " version INTEGER PRIMARY KEY," +
                " name TEXT NOT NULL," +
                " applied_at_utc TEXT NOT NULL);";
            create.ExecuteNonQuery();
        }

        var applied = new HashSet<int>();
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT version FROM SCHEMA_VERSION;";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                applied.Add(reader.GetInt32(0));
        }

        int count = 0;
        foreach (var (version, name, sql) in LoadMigrations())
        {
            if (applied.Contains(version))
                continue;

            using var tx = connection.BeginTransaction();
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            using (var record = connection.CreateCommand())
            {
                record.Transaction = tx;
                record.CommandText =
                    "INSERT INTO SCHEMA_VERSION (version, name, applied_at_utc) VALUES ($v, $n, $t);";
                record.Parameters.AddWithValue("$v", version);
                record.Parameters.AddWithValue("$n", name);
                record.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
                record.ExecuteNonQuery();
            }
            tx.Commit();
            count++;
        }

        EnsureSrsColumnsAndRoleAlignment(connection);
        return count;
    }

    private static void EnsureSrsColumnsAndRoleAlignment(SqliteConnection connection)
    {
        var sensorCols = GetColumns(connection, "SENSOR");
        if (!sensorCols.Contains("mqtt_topic"))
            Exec(connection, "ALTER TABLE SENSOR ADD COLUMN mqtt_topic TEXT NOT NULL DEFAULT '';");
        if (!sensorCols.Contains("status"))
            Exec(connection, "ALTER TABLE SENSOR ADD COLUMN status TEXT NOT NULL DEFAULT 'online';");

        var predCols = GetColumns(connection, "PREDICTION");
        if (!predCols.Contains("risk_level"))
            Exec(connection, "ALTER TABLE PREDICTION ADD COLUMN risk_level TEXT NOT NULL DEFAULT 'Normal';");

        string? appUserSql = GetTableSql(connection, "APP_USER");
        if (appUserSql is not null && appUserSql.Contains("'Viewer'", StringComparison.Ordinal))
        {
            Exec(connection, "PRAGMA foreign_keys = OFF;");
            using var tx = connection.BeginTransaction();
            Exec(connection,
                "CREATE TABLE APP_USER_NEW (" +
                " user_id INTEGER PRIMARY KEY AUTOINCREMENT," +
                " username TEXT NOT NULL UNIQUE COLLATE NOCASE," +
                " display_name TEXT NOT NULL," +
                " role TEXT NOT NULL CHECK (role IN ('Admin', 'Operator', 'Maintenance Engineer'))," +
                " password_hash TEXT NOT NULL," +
                " created_at_utc TEXT NOT NULL);" +
                "INSERT INTO APP_USER_NEW (user_id, username, display_name, role, password_hash, created_at_utc)" +
                " SELECT user_id, username, display_name," +
                " CASE WHEN role = 'Viewer' THEN 'Maintenance Engineer' ELSE role END," +
                " password_hash, created_at_utc FROM APP_USER;" +
                "DROP TABLE APP_USER;" +
                "ALTER TABLE APP_USER_NEW RENAME TO APP_USER;", tx);
            tx.Commit();
            Exec(connection, "PRAGMA foreign_keys = ON;");
        }
    }

    private static string? GetTableSql(SqliteConnection connection, string table)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $t;";
        cmd.Parameters.AddWithValue("$t", table);
        return cmd.ExecuteScalar() as string;
    }

    private static HashSet<string> GetColumns(SqliteConnection connection, string table)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var r = cmd.ExecuteReader();
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read())
            cols.Add(r.GetString(1));
        return cols;
    }

    private static void Exec(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Highest applied schema version (0 if none).</summary>
    public int CurrentSchemaVersion()
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT COALESCE(MAX(version), 0) FROM SCHEMA_VERSION " +
            "WHERE EXISTS (SELECT 1 FROM sqlite_master WHERE name = 'SCHEMA_VERSION');";
        try
        {
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    // Embedded resources named like "...Migrations.001_initial_schema.sql", applied in version order.
    private static IEnumerable<(int Version, string Name, string Sql)> LoadMigrations()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var migrations = new List<(int, string, string)>();

        foreach (string resource in assembly.GetManifestResourceNames())
        {
            if (!resource.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                continue;

            int marker = resource.IndexOf("Migrations.", StringComparison.Ordinal);
            if (marker < 0)
                continue;

            string fileName = resource[(marker + "Migrations.".Length)..];
            int underscore = fileName.IndexOf('_');
            if (underscore <= 0 || !int.TryParse(fileName[..underscore], out int version))
                continue;

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            migrations.Add((version, fileName, reader.ReadToEnd()));
        }

        return migrations.OrderBy(m => m.Item1);
    }
}
