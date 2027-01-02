<#
.SYNOPSIS
  Starts the complete ForgeGuard stack in separate PowerShell windows:
  1. Mosquitto MQTT Broker (127.0.0.1:1883)
  2. Python FastAPI ML Service - LSTM Autoencoder (127.0.0.1:8000)
  3. C# SensorMonitor.Web + SignalR Hub + SQLite (127.0.0.1:5050)
  4. C# SensorMonitor.Ingest MQTT Subscriber (QoS 1 + LWT)
  5. Python MQTT Replay Publisher (pump1..pump3 with LWT)
  6. React + 3D Digital Twin Dashboard (127.0.0.1:5173)

.DESCRIPTION
  Stop all services by closing the opened PowerShell windows or running:
    Get-Process mosquitto,uvicorn,SensorMonitor.Web,SensorMonitor.Ingest,node -ErrorAction SilentlyContinue | Stop-Process
#>
param(
    [string]$Scenario = "live",
    [double]$Speed = 1,
    [int]$ControlPort = 8090
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$VenvPy = Join-Path $Root ".venv\Scripts\python.exe"
$Mosquitto = "C:\Program Files\mosquitto\mosquitto.exe"

if (-not (Test-Path $VenvPy)) {
    throw "Missing Python virtual environment at $VenvPy"
}
if (-not (Test-Path $Mosquitto)) {
    throw "Missing Mosquitto at $Mosquitto"
}
if (-not (Test-Path (Join-Path $Root "dashboard\node_modules"))) {
    throw "Missing dashboard\node_modules. Run 'cd dashboard; npm install' first."
}

$ports = @(1883, 8000, 5050, 5173)
foreach ($port in $ports) {
    $inUse = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue
    if ($inUse) {
        Write-Warning "Port $port is already in use (PID $($inUse[0].OwningProcess)). Close existing process before starting if conflicts occur."
    }
}

Write-Host "Starting ForgeGuard services from $Root..." -ForegroundColor Cyan

Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$Root\broker'; & '$Mosquitto' -c mosquitto.conf -v"
Start-Sleep -Seconds 1

Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$Root\ml-service'; & '$VenvPy' -m uvicorn main:app --host 127.0.0.1 --port 8000"
Start-Sleep -Seconds 2

Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$Root'; dotnet run --project csharp/SensorMonitor.Web/SensorMonitor.Web.csproj --urls http://127.0.0.1:5050"
Start-Sleep -Seconds 3

Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$Root'; dotnet run --project csharp/SensorMonitor.Ingest/SensorMonitor.Ingest.csproj -- --host 127.0.0.1 --port 1883 --user forgeguard_sub --pass forgeguard123 --web-url http://127.0.0.1:5050"
Start-Sleep -Seconds 2

Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$Root'; & '$VenvPy' simulator/replay_publisher.py --scenario $Scenario --speed $Speed --control-port $ControlPort --host 127.0.0.1 --username forgeguard_pub --password forgeguard123"

Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$Root\dashboard'; npm run dev -- --host 127.0.0.1 --port 5173"

Write-Host ""
Write-Host "ForgeGuard launched!" -ForegroundColor Green
Write-Host "  Dashboard : http://127.0.0.1:5173"
Write-Host "  Web API   : http://127.0.0.1:5050/api/health"
Write-Host "  ML API    : http://127.0.0.1:8000/health"
Write-Host ""
Write-Host "Demo Accounts:"
Write-Host "  Operator             : operator@forgeguard.local / Operator@123!"
Write-Host "  Maintenance Engineer : engineer@forgeguard.local / Engineer@123!"
Write-Host "  Admin                : admin@forgeguard.local    / Admin@123!"
Write-Host ""
Write-Host "To stop all services, close the 6 PowerShell windows or run:"
Write-Host "  Get-Process mosquitto,SensorMonitor.Web,SensorMonitor.Ingest,node -ErrorAction SilentlyContinue | Stop-Process"
