using SensorMonitor.Persistence;

// D11 restart demo. Run "write" once, close the program, then run "show" in a NEW process:
// the rows printed by "show" prove that data survived the application restart.
//
//   dotnet run --project csharp/SensorMonitor.Persistence.Demo -- write
//   dotnet run --project csharp/SensorMonitor.Persistence.Demo -- show
//   dotnet run --project csharp/SensorMonitor.Persistence.Demo -- reset

string command = args.Length > 0 ? args[0].ToLowerInvariant() : "show";
string dbPath = Environment.GetEnvironmentVariable("FORGEGUARD_DB")
                ?? Path.Combine("data", "forgeguard.db");

if (command == "reset")
{
    foreach (string suffix in new[] { "", "-wal", "-shm" })
    {
        string f = dbPath + suffix;
        if (File.Exists(f)) File.Delete(f);
    }
    Console.WriteLine($"[reset] Deleted {Path.GetFullPath(dbPath)}");
    return 0;
}

var db = new ForgeGuardDatabase(dbPath);
int applied = db.Migrate();
var repo = new ForgeGuardRepository(db);

Console.WriteLine($"[db] {db.DatabasePath}");
Console.WriteLine($"[db] migrations applied this run: {applied}, schema version: {db.CurrentSchemaVersion()}");

switch (command)
{
    case "write":
        ForgeGuardSeeder.SeedDefaults(repo);
        if (repo.GetUser("operator1") is null)
            repo.CreateUser("operator1", "Line 1 Operator", UserRoles.Operator, "ChangeMe!123");

        long vibSensor = repo.ListSensors("pump2").First(s => s.SensorType == "vibration").SensorId;
        var now = DateTimeOffset.UtcNow;
        var alertId = Guid.NewGuid();
        repo.InsertAlert(new AlertEntity(alertId, "pump2", vibSensor, AlertCategories.Threshold,
            AlertSeverities.Warning, "Vibration above warning limit", 47.3,
            ForgeGuardSeeder.VibrationWarning, now));
        repo.UpdateMachineStatus("pump2", MachineStatuses.Warning, now);
        repo.InsertPrediction("pump2", now.AddSeconds(-30), now, 0.61, true, "lstm-ae-v1");

        Console.WriteLine($"[write] Stored alert {alertId} and one prediction for pump2. Now close and run 'show'.");
        break;

    case "show":
        break;

    default:
        Console.Error.WriteLine("Usage: write | show | reset");
        return 1;
}

var counts = repo.CountRows();
Console.WriteLine(
    $"[rows] APP_USER={counts.Users} MACHINE={counts.Machines} SENSOR={counts.Sensors} " +
    $"THRESHOLD={counts.Thresholds} ALERT={counts.Alerts} PREDICTION={counts.Predictions}");

foreach (var m in repo.ListMachines())
    Console.WriteLine($"[machine] {m.MachineId,-6} status={m.Status,-13} last_seen={m.LastSeenUtc?.ToString("O") ?? "-"}");

foreach (var a in repo.QueryAlerts(limit: 5))
    Console.WriteLine($"[alert] {a.CreatedAtUtc:O} {a.MachineId} {a.Severity} {a.Category}: {a.Message}");

foreach (var p in repo.RecentPredictions("pump2", 5))
    Console.WriteLine($"[prediction] pump2 score={p.Score:F2} anomaly={p.IsAnomaly} model={p.ModelVersion}");

var user = repo.Authenticate("operator1", "ChangeMe!123");
Console.WriteLine(user is null ? "[auth] operator1 not found" : $"[auth] operator1 login OK (role={user.Role})");
return 0;
