import { Suspense, useState } from 'react';
import { Canvas } from '@react-three/fiber';
import * as THREE from 'three';
import PumpScene from './PumpScene.jsx';
import Fallback2D from './Fallback2D.jsx';
import ViewerErrorBoundary from './ViewerErrorBoundary.jsx';
import InspectPanel from './InspectPanel.jsx';
import { IconCube, IconReset } from './Icons.jsx';
import { createHttpStatsClient, mockStats } from '../lib/statsClient.js';
import { hasWebGL } from '../lib/webgl.js';

const useApi = Boolean(import.meta.env.VITE_API_TARGET);
const defaultGetStats = useApi ? createHttpStatsClient() : mockStats;

/**
 * Read-only 3D Digital Twin card with orbit/zoom, 2D fallback toggle, and M5 click-to-inspect.
 */
export default function DigitalTwin({
  machines,
  modelUrl = '/models/pumps.glb',
  getStats = defaultGetStats,
  simulated = !useApi,
  selectedId: controlledSelectedId,
  onSelect: controlledOnSelect,
  externalResetCount = 0,
}) {
  const [internalSelectedId, setInternalSelectedId] = useState(null);
  const [webgl] = useState(() => hasWebGL());
  const [contextLost, setContextLost] = useState(false);
  const [force2D, setForce2D] = useState(false);
  const [resetCount, setResetCount] = useState(0);

  const isControlled = controlledSelectedId !== undefined;
  const selectedId = isControlled ? controlledSelectedId : internalSelectedId;
  const setSelectedId = (id) => {
    if (!isControlled) setInternalSelectedId(id);
    controlledOnSelect?.(id);
  };

  const show2D = force2D || !webgl || contextLost;

  const renderFallback = (reason) => (
    <Fallback2D
      machines={machines}
      reason={reason}
      selectedId={selectedId}
      onSelect={setSelectedId}
    />
  );

  let view;
  if (force2D) {
    view = renderFallback('2D schematic mode enabled.');
  } else if (!webgl) {
    view = renderFallback('WebGL is not available.');
  } else if (contextLost) {
    view = renderFallback('The graphics context was lost.');
  } else {
    view = (
      <ViewerErrorBoundary
        key={modelUrl}
        fallback={renderFallback('The 3D model could not be shown.')}
      >
        <div className="twin-stage">
          <Suspense fallback={<p className="loading">Loading 3D pump digital twin…</p>}>
            <Canvas
              shadows
              camera={{ fov: 35, position: [1.5, 3.05, 8.6] }}
              dpr={[1, 2]}
              gl={{
                antialias: true,
                toneMapping: THREE.ACESFilmicToneMapping,
                toneMappingExposure: 1.1,
                outputColorSpace: THREE.SRGBColorSpace,
              }}
              onPointerMissed={() => setSelectedId(null)}
              onCreated={({ gl }) =>
                gl.domElement.addEventListener('webglcontextlost', () => {
                  if (gl.domElement.isConnected) setContextLost(true);
                })
              }
            >
              <PumpScene
                machines={machines}
                selectedId={selectedId}
                onSelect={setSelectedId}
                resetCount={resetCount + externalResetCount}
              />
            </Canvas>
          </Suspense>
        </div>
      </ViewerErrorBoundary>
    );
  }

  return (
    <section className="frost-card" aria-label="3D Digital Twin">
      <header className="card-header">
        <div className="card-title-group">
          <h2>3D Digital Twin</h2>
          <p className="card-subtitle">
            Click any pump to inspect live telemetry · Orbit / Zoom enabled
          </p>
        </div>
        <div className="twin-toolbar">
          <button
            type="button"
            className="btn-icon"
            disabled={show2D}
            title="Reset 3D camera framing"
            onClick={() => setResetCount((c) => c + 1)}
          >
            <IconReset size={15} />
            <span>Reset View</span>
          </button>
          <button
            type="button"
            className="btn-icon"
            aria-pressed={force2D}
            onClick={() => setForce2D((prev) => !prev)}
          >
            <IconCube size={15} />
            <span>{force2D ? '3D View' : '2D View'}</span>
          </button>
        </div>
      </header>

      {view}

      {selectedId && getStats && (
        <InspectPanel
          machineId={selectedId}
          data={machines[selectedId]}
          getStats={getStats}
          simulated={simulated}
          onClose={() => setSelectedId(null)}
        />
      )}
    </section>
  );
}
