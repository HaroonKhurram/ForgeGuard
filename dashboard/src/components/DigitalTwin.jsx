import { Suspense, useState } from 'react';
import { Canvas } from '@react-three/fiber';
import PumpScene from './PumpScene.jsx';
import Fallback2D from './Fallback2D.jsx';
import ViewerErrorBoundary from './ViewerErrorBoundary.jsx';
import InspectPanel from './InspectPanel.jsx';
import { MACHINE_IDS, STATUS_COLORS, formatReading, normalizeStatus } from '../lib/status.js';
import { createHttpStatsClient, mockStats } from '../lib/statsClient.js';
import { hasWebGL } from '../lib/webgl.js';

const useApi = Boolean(import.meta.env.VITE_API_TARGET);
const defaultGetStats = useApi ? createHttpStatsClient() : mockStats;

/**
 * Read-only 3D view of the pumps with click-to-inspect.
 * machines: { pump1: { status, vibration, temperature }, ... }
 */
export default function DigitalTwin({
  machines,
  modelUrl = '/models/pumps.glb',
  getStats = defaultGetStats,
  simulated = !useApi,
}) {
  const [selectedId, setSelectedId] = useState(null);
  const [webgl] = useState(() => hasWebGL());
  const [contextLost, setContextLost] = useState(false);

  const fallback = (reason) => <Fallback2D machines={machines} reason={reason} />;
  let view;
  if (!webgl) view = fallback('WebGL is not available.');
  else if (contextLost) view = fallback('The graphics context was lost.');
  else {
    view = (
      <ViewerErrorBoundary key={modelUrl} fallback={fallback('The 3D model could not be shown.')}>
        <div className="viewer">
          <Suspense fallback={<p className="loading">Loading 3D model…</p>}>
            <Canvas
              camera={{ fov: 45 }}
              dpr={[1, 1.5]}
              onPointerMissed={() => setSelectedId(null)}
              onCreated={({ gl }) =>
                gl.domElement.addEventListener('webglcontextlost', () => {
                  // Ignore the deliberate context release that happens on unmount.
                  if (gl.domElement.isConnected) setContextLost(true);
                })
              }
            >
              <PumpScene modelUrl={modelUrl} machines={machines} selectedId={selectedId} onSelect={setSelectedId} />
            </Canvas>
          </Suspense>
        </div>
      </ViewerErrorBoundary>
    );
  }

  return (
    <>
      {/* Buttons give keyboard access and keep inspection working in the 2D fallback. */}
      <nav className="pumps" aria-label="Select a machine">
        {MACHINE_IDS.map((id) => {
          const machine = machines[id] ?? {};
          const status = normalizeStatus(machine.status);
          return (
            <button
              key={id}
              type="button"
              aria-pressed={id === selectedId}
              style={{ borderLeftColor: STATUS_COLORS[status] }}
              onClick={() => setSelectedId(id)}
            >
              <span>{id} · {status}</span>
              <span className="sensor-meta">
                Vib: {formatReading(machine.vibration)} · Temp: {formatReading(machine.temperature, ' °C')}
                {machine.lastAlert ? ` · Alert: ${machine.lastAlert.severity}` : ''}
              </span>
            </button>
          );
        })}
      </nav>
      {view}
      {selectedId && (
        <InspectPanel
          machineId={selectedId}
          data={machines[selectedId]}
          getStats={getStats}
          simulated={simulated}
          onClose={() => setSelectedId(null)}
        />
      )}
    </>
  );
}
