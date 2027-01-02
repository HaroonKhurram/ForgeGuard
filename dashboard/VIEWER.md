# ForgeGuard 3D Digital Twin (tasks M3, M5, M6)

Read-only viewer. It never sends commands to machines.

## Run
    npm install
    npm run dev      # http://localhost:5173
    npm test

## M3: viewer
- `<DigitalTwin machines={...} />` loads `public/models/pumps.glb` with lighting and orbit/zoom.
- Falls back to 2D cards if WebGL is unavailable, the graphics context is lost,
  or the model fails to load or lacks `pump1`, `pump2`, `pump3`.
- Put the Blender export from task M2 (`models3d/pumps.glb`) in `public/models/`.

## For M4 (live data)
Pass `machines` as `{ pump1: { status, vibration, temperature }, ... }`,
with status one of `Normal`, `Warning`, `Critical`, `SensorOffline`.

## M5: inspect a machine
Click a pump (or its button) to see window Max/Min/Sum/Average from the Segment Tree.
The selected pump gets a blue ring; Warning and Critical pumps pulse.

`GET /api/machines/{id}/stats?sensor=vibration|temperature&minutes=1..60`
returns `{ count, min, max, sum, toUtc }`, or `{ count: 0 }` when there is no data.

To use real data:
1. `dotnet run --project csharp/SensorMonitor.Web --launch-profile http`
2. Create `dashboard/.env.local` containing `VITE_API_TARGET=http://localhost:5087`
3. `npm run dev`, then `scripts/send-test-data.ps1` for test readings.

Without `.env.local` the numbers are simulated and labelled as such.

## M6: animation
- Impellers (`pumpN_impeller`) rotate while a pump is online and vibration is above 1 m/s².
- Pump shake grows with vibration (full scale 70 m/s²). Tune the values in `src/lib/motion.js`.
- It reads `machines[id].vibration`, so M4 live data drives it without further changes.
- Motion is off when the system asks for reduced motion.
- Performance check: open `http://localhost:5173/?fps` on the target laptop.
