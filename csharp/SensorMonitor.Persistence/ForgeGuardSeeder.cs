namespace SensorMonitor.Persistence;

/// <summary>
/// Seeds the default ForgeGuard plant layout: pump1..pump3, each with vibration and
/// temperature sensors and starting thresholds. Safe to run repeatedly (upserts).
/// </summary>
public static class ForgeGuardSeeder
{
    public static readonly string[] MachineIds = { "pump1", "pump2", "pump3" };

    // Initial project defaults derived from CIRA pump A running levels (simulator README):
    // vibration A_ACR_Pmp.SV ~34.5 m/s^2 (normal max ~39), temperature A_Temp.PV ~39 degC.
    // The team can change them through UpsertThreshold.
    public const double VibrationWarning = 45.0;
    public const double VibrationCritical = 55.0;
    public const double TemperatureWarning = 42.0;
    public const double TemperatureCritical = 45.0;
    public const int CooldownSeconds = 30;

    public static void SeedDefaults(ForgeGuardRepository repo)
    {
        ArgumentNullException.ThrowIfNull(repo);

        foreach (string id in MachineIds)
        {
            if (repo.GetMachine(id) is null)
            {
                repo.UpsertMachine(new MachineEntity(
                    id, $"Pump {id[^1]}", "line1", MachineStatuses.Normal, null));
            }

            long vib = repo.EnsureSensor(id, "vibration", "m/s^2");
            long temp = repo.EnsureSensor(id, "temp", "degC");

            if (repo.GetThreshold(vib) is null)
                repo.UpsertThreshold(vib, VibrationWarning, VibrationCritical, CooldownSeconds);
            if (repo.GetThreshold(temp) is null)
                repo.UpsertThreshold(temp, TemperatureWarning, TemperatureCritical, CooldownSeconds);
        }
    }
}
