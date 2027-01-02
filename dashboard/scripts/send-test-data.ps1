# Posts 5 minutes of test readings (one every 5 s) for each pump to the running C# app.
param([string]$Url = "http://localhost:5087")
$now = (Get-Date).ToUniversalTime()
foreach ($pump in 1..3) {
    foreach ($i in 0..59) {
        $body = @{
            device_id = "pump$pump"
            time      = $now.AddSeconds(($i - 59) * 5).ToString("o")
            vibration = [math]::Round(0.5 * $pump + ($i % 10) * 0.05, 3)
            temp      = 45 + 5 * $pump + ($i % 6)
        } | ConvertTo-Json
        Invoke-RestMethod -Method Post -Uri "$Url/api/live/telemetry" -ContentType "application/json" -Body $body | Out-Null
    }
    Write-Host "pump$pump : 60 readings sent"
}
