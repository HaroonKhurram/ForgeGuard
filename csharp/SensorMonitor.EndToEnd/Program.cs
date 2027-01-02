using System.Text.Json;
using SensorMonitor.EndToEnd;

var runner = new ForgeGuardEndToEndRunner();
EndToEndDrillReport report = await runner.RunAllDrillsAsync();

Console.WriteLine("========================================================================");
Console.WriteLine("  ForgeGuard Task X1 — End-to-End Multi-Pump & Failure Drills Report    ");
Console.WriteLine("========================================================================");

foreach (DrillResult d in report.Drills)
{
    Console.WriteLine($"[Drill {d.DrillNumber}] {(d.Passed ? "PASS" : "FAIL")} — {d.Name}");
    foreach (var kv in d.Evidence)
        Console.WriteLine($"    • {kv.Key}: {JsonSerializer.Serialize(kv.Value)}");
}

string outPath = args.Length > 0 ? args[0] : Path.Combine("docs", "x1_drill_evidence.json");
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

Console.WriteLine("------------------------------------------------------------------------");
Console.WriteLine($"Overall Status: {(report.AllPassed ? "ALL 5 DRILLS PASSED" : "FAILED")} | Evidence -> {outPath}");
return report.AllPassed ? 0 : 1;
