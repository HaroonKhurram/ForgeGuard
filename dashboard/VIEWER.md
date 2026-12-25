# ForgeGuard 3D Digital Twin (tasks M3, M5)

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
