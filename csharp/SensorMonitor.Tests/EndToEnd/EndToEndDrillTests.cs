using SensorMonitor.EndToEnd;

namespace SensorMonitor.Tests.EndToEnd;

public sealed class EndToEndDrillTests
{
    [Fact]
    public async Task AllFiveMandatoryDemonstrationDrills_PassEndToEnd()
    {
        var runner = new ForgeGuardEndToEndRunner();
        EndToEndDrillReport report = await runner.RunAllDrillsAsync();

        Assert.Equal(5, report.Drills.Count);
        foreach (DrillResult drill in report.Drills)
            Assert.True(drill.Passed, $"Drill {drill.DrillNumber} ({drill.Name}) failed.");

        Assert.True(report.AllPassed);
    }
}
