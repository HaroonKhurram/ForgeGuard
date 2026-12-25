import { Suspense, useState } from 'react';
import { Canvas } from '@react-three/fiber';
import PumpScene from './PumpScene.jsx';
import Fallback2D from './Fallback2D.jsx';
import ViewerErrorBoundary from './ViewerErrorBoundary.jsx';
import { hasWebGL } from '../lib/webgl.js';

/**
 * Read-only 3D view of the pumps.
 * machines: { pump1: { status, vibration, temperature }, ... }
 */
export default function DigitalTwin({ machines, modelUrl = '/models/pumps.glb' }) {
  const [webgl] = useState(() => hasWebGL());
  const [contextLost, setContextLost] = useState(false);

  if (!webgl) return <Fallback2D machines={machines} reason="WebGL is not available." />;
  if (contextLost) return <Fallback2D machines={machines} reason="The graphics context was lost." />;

  return (
    <ViewerErrorBoundary
      key={modelUrl}
      fallback={<Fallback2D machines={machines} reason="The 3D model could not be shown." />}
    >
      <div className="viewer">
        <Suspense fallback={<p className="loading">Loading 3D model…</p>}>
          <Canvas
            camera={{ fov: 45 }}
            dpr={[1, 1.5]}
            onCreated={({ gl }) =>
              gl.domElement.addEventListener('webglcontextlost', () => {
                // Ignore the deliberate context release that happens on unmount.
                if (gl.domElement.isConnected) setContextLost(true);
              })
            }
          >
            <PumpScene modelUrl={modelUrl} machines={machines} />
          </Canvas>
        </Suspense>
      </div>
    </ViewerErrorBoundary>
  );
}
