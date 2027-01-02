using Microsoft.Data.Sqlite;
using SensorMonitor.Persistence;

namespace SensorMonitor.Tests.Persistence;

public sealed class ForgeGuardPersistenceTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;

    public ForgeGuardPersistenceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "forgeguard-d11-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "forgeguard.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private (ForgeGuardDatabase Db, ForgeGuardRepository Repo) Open()
    {
        var db = new ForgeGuardDatabase(_dbPath);
        db.Migrate();
        return (db, new ForgeGuardRepository(db));
    }

    [Fact]
    public void Migrate_CreatesAllSixTables_AndIsIdempotent()
    {
        var db = new ForgeGuardDatabase(_dbPath);
        Assert.Equal(1, db.Migrate());
        Assert.Equal(0, db.Migrate()); // second start applies nothing
        Assert.Equal(1, db.CurrentSchemaVersion());

        using var c = db.OpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        var tables = new HashSet<string>();
        using (var r = cmd.ExecuteReader())
            while (r.Read()) tables.Add(r.GetString(0));

        foreach (var t in new[] { "APP_USER", "MACHINE", "SENSOR", "THRESHOLD", "ALERT", "PREDICTION" })
            Assert.Contains(t, tables);
    }

    [Fact]
    public void Data_SurvivesApplicationRestart()
    {
        Guid alertId = Guid.NewGuid();
        var created = new DateTimeOffset(2026, 4, 9, 12, 0, 0, TimeSpan.Zero);

        // "First run" of the application.
        {
            var (_, repo) = Open();
            ForgeGuardSeeder.SeedDefaults(repo);
            repo.CreateUser("op", "Operator", UserRoles.Operator, "s3cret!");
            long sensor = repo.ListSensors("pump1").First(s => s.SensorType == "vibration").SensorId;
            repo.InsertAlert(new AlertEntity(alertId, "pump1", sensor, AlertCategories.Threshold,
                AlertSeverities.Critical, "Vibration critical", 58.6, 55.0, created));
            repo.InsertPrediction("pump1", created.AddSeconds(-30), created, 0.72, true, "lstm-ae-v1");
            repo.UpdateMachineStatus("pump1", MachineStatuses.Critical, created);
        }

        // Simulate process exit: drop every pooled handle to the file.
        SqliteConnection.ClearAllPools();

        // "Second run": brand-new objects over the same file.
        {
            var (_, repo) = Open();
            var counts = repo.CountRows();
            Assert.Equal(new TableCounts(1, 3, 6, 6, 1, 1), counts);

            var alert = Assert.Single(repo.QueryAlerts());
            Assert.Equal(alertId, alert.AlertId);
            Assert.Equal(created, alert.CreatedAtUtc);
            Assert.Equal(58.6, alert.ObservedValue);

            Assert.Equal(MachineStatuses.Critical, repo.GetMachine("pump1")!.Status);
            var prediction = Assert.Single(repo.RecentPredictions("pump1"));
            Assert.True(prediction.IsAnomaly);
            Assert.Equal("lstm-ae-v1", prediction.ModelVersion);
            Assert.NotNull(repo.Authenticate("op", "s3cret!"));
        }
    }

    [Fact]
    public void Seeder_IsRepeatable_AndCreatesThreeMachinesWithTwoSensorsEach()
    {
        var (_, repo) = Open();
        ForgeGuardSeeder.SeedDefaults(repo);
        ForgeGuardSeeder.SeedDefaults(repo);

        Assert.Equal(3, repo.ListMachines().Count);
        Assert.Equal(6, repo.ListSensors().Count);
        foreach (var s in repo.ListSensors())
            Assert.NotNull(repo.GetThreshold(s.SensorId));
    }

    [Fact]
    public void Users_PasswordsAreHashed_AndUsernamesUnique()
    {
        var (db, repo) = Open();
        repo.CreateUser("admin", "Admin", UserRoles.Admin, "P@ssw0rd");

        var user = repo.GetUser("ADMIN"); // case-insensitive username
        Assert.NotNull(user);
        Assert.DoesNotContain("P@ssw0rd", user!.PasswordHash);
        Assert.StartsWith("pbkdf2-sha256$", user.PasswordHash);
        Assert.NotNull(repo.Authenticate("admin", "P@ssw0rd"));
        Assert.Null(repo.Authenticate("admin", "wrong"));

        Assert.Throws<SqliteException>(() => repo.CreateUser("admin", "Dup", UserRoles.MaintenanceEngineer, "x"));
        Assert.Throws<SqliteException>(() => repo.CreateUser("bad", "Bad", "Hacker", "x"));
    }

    [Fact]
    public void Thresholds_RejectCriticalBelowWarning_AndUpsertReplaces()
    {
        var (_, repo) = Open();
        ForgeGuardSeeder.SeedDefaults(repo);
        long sensor = repo.ListSensors("pump3").First().SensorId;

        Assert.Throws<ArgumentException>(() => repo.UpsertThreshold(sensor, 5, 4, 10));

        repo.UpsertThreshold(sensor, 2.0, 3.0, 45);
        var t = repo.GetThreshold(sensor)!;
        Assert.Equal(2.0, t.WarningLimit);
        Assert.Equal(3.0, t.CriticalLimit);
        Assert.Equal(45, t.CooldownSeconds);
        Assert.Equal(6, repo.CountRows().Thresholds); // replaced, not duplicated
    }

    [Fact]
    public void ForeignKeys_AreEnforced()
    {
        var (_, repo) = Open();
        Assert.Throws<SqliteException>(() =>
            repo.InsertAlert(new AlertEntity(Guid.NewGuid(), "ghost-pump", null, AlertCategories.Threshold,
                AlertSeverities.Info, "x", null, null, DateTimeOffset.UtcNow)));
        Assert.Throws<SqliteException>(() => repo.EnsureSensor("ghost-pump", "vibration", "m/s^2"));
    }

    [Fact]
    public void Alerts_DuplicateIdIgnored_FiltersWork_AndAcknowledgeOnce()
    {
        var (_, repo) = Open();
        ForgeGuardSeeder.SeedDefaults(repo);
        long userId = repo.CreateUser("op", "Operator", UserRoles.Operator, "pw");
        var t0 = new DateTimeOffset(2026, 4, 9, 12, 0, 0, TimeSpan.Zero);

        var info = new AlertEntity(Guid.NewGuid(), "pump1", null, AlertCategories.Threshold, AlertSeverities.Info, "i", null, null, t0);
        var warn = new AlertEntity(Guid.NewGuid(), "pump1", null, AlertCategories.DeepAnomaly, AlertSeverities.Warning, "w", null, null, t0.AddMinutes(1));
        var crit = new AlertEntity(Guid.NewGuid(), "pump2", null, AlertCategories.SensorOffline, AlertSeverities.Critical, "c", null, null, t0.AddMinutes(2));

        Assert.True(repo.InsertAlert(info));
        Assert.True(repo.InsertAlert(warn));
        Assert.True(repo.InsertAlert(crit));
        Assert.False(repo.InsertAlert(warn)); // same alert_id => ignored

        Assert.Equal(new[] { crit.AlertId, warn.AlertId, info.AlertId }, repo.QueryAlerts().Select(a => a.AlertId));
        Assert.Equal(2, repo.QueryAlerts(machineId: "PUMP1").Count);
        Assert.Equal(2, repo.QueryAlerts(minSeverity: AlertSeverities.Warning).Count);
        Assert.Single(repo.QueryAlerts(machineId: "pump1", minSeverity: AlertSeverities.Warning));
        Assert.Single(repo.QueryAlerts(sinceUtc: t0.AddMinutes(2)));
        Assert.Single(repo.QueryAlerts(limit: 1));

        Assert.True(repo.AcknowledgeAlert(crit.AlertId, userId, t0.AddMinutes(5)));
        Assert.False(repo.AcknowledgeAlert(crit.AlertId, userId, t0.AddMinutes(6)));
        Assert.Equal(userId, repo.QueryAlerts(machineId: "pump2").Single().AcknowledgedByUserId);
    }

    [Fact]
    public void Predictions_RoundTrip_NewestFirst_AndValidateWindow()
    {
        var (_, repo) = Open();
        ForgeGuardSeeder.SeedDefaults(repo);
        var t0 = new DateTimeOffset(2026, 4, 9, 12, 0, 0, TimeSpan.Zero);

        repo.InsertPrediction("pump3", t0, t0.AddSeconds(30), 0.10, false, "lstm-ae-v1");
        repo.InsertPrediction("pump3", t0.AddSeconds(30), t0.AddSeconds(60), 0.90, true, "lstm-ae-v1");

        var recent = repo.RecentPredictions("pump3");
        Assert.Equal(2, recent.Count);
        Assert.Equal(0.90, recent[0].Score);
        Assert.True(recent[0].IsAnomaly);
        Assert.False(recent[1].IsAnomaly);

        Assert.Throws<ArgumentException>(() =>
            repo.InsertPrediction("pump3", t0.AddSeconds(10), t0, 0.5, false, "v"));
    }

    [Fact]
    public void Queries_AreParameterised_AgainstSqlInjection()
    {
        var (_, repo) = Open();
        ForgeGuardSeeder.SeedDefaults(repo);

        Assert.Null(repo.GetUser("x' OR '1'='1"));
        Assert.Empty(repo.QueryAlerts(machineId: "pump1'; DROP TABLE ALERT; --"));
        Assert.Equal(3, repo.ListMachines().Count); // tables untouched
    }

    [Fact]
    public void PasswordHasher_UsesRandomSalt()
    {
        string a = PasswordHasher.Hash("same");
        string b = PasswordHasher.Hash("same");
        Assert.NotEqual(a, b);
        Assert.True(PasswordHasher.Verify("same", a));
        Assert.True(PasswordHasher.Verify("same", b));
        Assert.False(PasswordHasher.Verify("same", "garbage"));
    }
}
