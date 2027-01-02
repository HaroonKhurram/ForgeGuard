# SensorMonitor.Web — Real-Time SignalR Push Hub (Task N9)

ASP.NET Core web host providing real-time WebSocket push from the backend to browser dashboards via SignalR.

## Endpoints
- **SignalR Hub:** `/hubs/telemetry`
- **Health Check:** `GET /api/health`
- **Internal Push Routes (called by `SensorMonitor.Ingest`):**
  - `POST /api/live/telemetry` → broadcasts `TelemetryReceived`
  - `POST /api/live/alerts` → broadcasts `AlertRaised`
  - `POST /api/live/status` → broadcasts `MachineStatusChanged`

## Client Events (`@microsoft/signalr`)
1. **`TelemetryReceived`**
   ```json
   {
     "device_id": "pump1",
     "time": "2026-12-01T15:40:00Z",
     "vibration": 0.542,
     "temp": 62.4
   }