namespace SensorMonitor.Ingest.Validation;

public record Reading(
    string DeviceId,
    DateTime Time,
    double Vibration,
    double Temp
);
