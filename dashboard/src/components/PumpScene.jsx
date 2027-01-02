import { useEffect, useLayoutEffect, useState } from 'react';
import { useThree } from '@react-three/fiber';
import { OrbitControls, Stats } from '@react-three/drei';
import * as THREE from 'three';
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js';
import { MACHINE_IDS } from '../lib/status.js';
import IndustrialPump from './IndustrialPump.jsx';

// Open the page with ?fps to check the frame rate.
const showFps = new URLSearchParams(globalThis.location?.search).has('fps');

const PUMP_POSITIONS = {
  pump1: [-2.35, 0, 0],
  pump2: [0, 0, 0],
  pump3: [2.35, 0, 0],
};

/** Offline-safe procedural studio environment map for crisp metallic & clearcoat highlights. */
function StudioEnvironment() {
  const gl = useThree((s) => s.gl);
  const scene = useThree((s) => s.scene);

  useEffect(() => {
    const pmrem = new THREE.PMREMGenerator(gl);
    const room = new RoomEnvironment();
    const rt = pmrem.fromScene(room, 0.04);
    scene.environment = rt.texture;
    scene.environmentIntensity = 0.72;
    return () => {
      scene.environment = null;
      rt.dispose();
      room.dispose();
      pmrem.dispose();
    };
  }, [gl, scene]);

  return null;
}

/** Elevated 3/4 hero camera framing so all 3 pumps fill ~75% of the viewport cleanly. */
function FrameStudio({ resetCount = 0 }) {
  const camera = useThree((s) => s.camera);
  const controls = useThree((s) => s.controls);

  useLayoutEffect(() => {
    if (!controls) return;
    camera.position.set(1.5, 3.05, 8.6);
    camera.near = 0.1;
    camera.far = 80;
    camera.updateProjectionMatrix();
    controls.target.set(0, 0.36, 0);
    controls.minDistance = 3.2;
    controls.maxDistance = 16;
    controls.update();
  }, [camera, controls, resetCount]);

  return null;
}

export default function PumpScene({ machines, selectedId, onSelect, resetCount = 0 }) {
  const [hoveredId, setHoveredId] = useState(null);

  useEffect(() => {
    document.body.style.cursor = hoveredId ? 'pointer' : 'auto';
    return () => {
      document.body.style.cursor = 'auto';
    };
  }, [hoveredId]);

  return (
    <>
      <color attach="background" args={['#0C1838']} />
      <fog attach="fog" args={['#0C1838', 11, 22]} />
      <StudioEnvironment />

      {/* 3-point studio lighting tailored for deep blueprint stage */}
      <hemisphereLight args={['#DBEAFE', '#1E3A8A', 0.75]} />
      <directionalLight
        position={[7, 11, 8]}
        intensity={2.6}
        color="#FFFDF8"
        castShadow
        shadow-mapSize={[2048, 2048]}
        shadow-bias={-0.0004}
        shadow-normalBias={0.02}
        shadow-camera-left={-6}
        shadow-camera-right={6}
        shadow-camera-top={5}
        shadow-camera-bottom={-5}
        shadow-camera-near={1}
        shadow-camera-far={28}
      />
      <directionalLight position={[-7, 5, -7]} intensity={1.15} color="#60A5FA" />

      {/* Deep blueprint floor + shadow receiver */}
      <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, 0, 0]} receiveShadow>
        <planeGeometry args={[28, 28]} />
        <shadowMaterial transparent opacity={0.35} />
      </mesh>
      <gridHelper args={[24, 34, '#254480', '#162C58']} position={[0, 0.002, 0]} />

      {MACHINE_IDS.map((id, idx) => (
        <IndustrialPump
          key={id}
          id={id}
          position={PUMP_POSITIONS[id]}
          data={machines[id]}
          selected={selectedId === id}
          hovered={hoveredId === id}
          onSelect={onSelect}
          onHoverChange={setHoveredId}
          phaseIndex={idx}
        />
      ))}

      <OrbitControls makeDefault enableDamping maxPolarAngle={Math.PI / 2.08} />
      <FrameStudio resetCount={resetCount} />
      {showFps && <Stats />}
    </>
  );
}
