import { useEffect, useLayoutEffect, useMemo, useRef } from 'react';
import { useFrame, useThree } from '@react-three/fiber';
import { OrbitControls, Stats, useGLTF } from '@react-three/drei';
import * as THREE from 'three';
import { MACHINE_IDS, STATUS_COLORS, isFaulty, normalizeStatus } from '../lib/status.js';
import { IMPELLER_SPEED, isRunning, shakeAmplitude } from '../lib/motion.js';

// Open the page with ?fps to check the frame rate.
const showFps = new URLSearchParams(globalThis.location?.search).has('fps');

/** Loads the glTF file and returns a private copy with per-pump materials. */
function usePumpModel(url) {
  const { scene } = useGLTF(url);
  return useMemo(() => {
    const model = scene.clone(true);
    const pumps = MACHINE_IDS.map((id) => {
      const root = model.getObjectByName(id);
      // A wrong export must fail loudly so the 2D fallback takes over.
      if (!root) throw new Error(`Model ${url} has no object named "${id}"`);
      const materials = [];
      root.traverse((node) => {
        if (!node.isMesh) return;
        node.material = node.material.clone(); // otherwise tinting one pump tints all
        materials.push(node.material);
      });
      const box = new THREE.Box3().setFromObject(root);
      const center = box.getCenter(new THREE.Vector3());
      const size = box.getSize(new THREE.Vector3());
      const ring = { position: [center.x, box.min.y + 0.02, center.z], radius: Math.max(size.x, size.z) * 0.62 };
      const impeller = root.getObjectByName(`${id}_impeller`);
      return { id, root, materials, ring, impeller, rest: root.position.clone() };
    });
    return { model, pumps };
  }, [scene, url]);
}

/** Fits the camera to whatever scale the Blender export uses. */
function FrameModel({ model }) {
  const camera = useThree((s) => s.camera);
  const controls = useThree((s) => s.controls);
  useLayoutEffect(() => {
    if (!controls) return;
    const sphere = new THREE.Box3().setFromObject(model).getBoundingSphere(new THREE.Sphere());
    const distance = (sphere.radius / Math.sin((camera.fov * Math.PI) / 360)) * 0.85;
    camera.position.copy(sphere.center).addScaledVector(new THREE.Vector3(0, 0.55, 1).normalize(), distance);
    camera.near = distance / 100;
    camera.far = distance * 100;
    camera.updateProjectionMatrix();
    controls.target.copy(sphere.center);
    controls.minDistance = distance * 0.3;
    controls.maxDistance = distance * 2.5;
    controls.update();
  }, [model, camera, controls]);
  return null;
}

function findPumpId(object) {
  for (let node = object; node; node = node.parent) {
    if (MACHINE_IDS.includes(node.name)) return node.name;
  }
  return null; // floor or other scenery
}

export default function PumpScene({ modelUrl, machines, selectedId, onSelect }) {
  const { model, pumps } = usePumpModel(modelUrl);

  useEffect(() => {
    for (const { id, materials } of pumps) {
      const color = STATUS_COLORS[normalizeStatus(machines[id]?.status)];
      for (const material of materials) material.color.set(color);
    }
  }, [pumps, machines]);

  // Faulty pumps pulse; the selected pump glows steadily.
  useFrame(({ clock }) => {
    const pulse = (Math.sin(clock.elapsedTime * 4) + 1) / 2;
    for (const { id, materials } of pumps) {
      const status = normalizeStatus(machines[id]?.status);
      const intensity = isFaulty(status) ? 0.15 + pulse * 0.55 : id === selectedId ? 0.25 : 0;
      for (const material of materials) {
        material.emissive.set(STATUS_COLORS[status]);
        material.emissiveIntensity = intensity;
      }
    }
  });

  // M6: spin the impellers and shake each pump according to its vibration reading.
  // Objects are changed directly, so animation never re-renders React.
  const reducedMotion = useMemo(
    () => globalThis.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false,
    [],
  );
  const amplitudes = useRef({});

  useFrame(({ clock }, delta) => {
    if (reducedMotion) return;
    const step = Math.min(delta, 0.1); // no jump after the tab was hidden
    const t = clock.elapsedTime;
    pumps.forEach(({ id, root, impeller, rest }, index) => {
      const data = machines[id];
      if (impeller && isRunning(data)) impeller.rotation.x += IMPELLER_SPEED * step;
      // Ease towards the new level so a new reading does not snap.
      const amplitude = THREE.MathUtils.damp(amplitudes.current[id] ?? 0, shakeAmplitude(data), 6, step);
      amplitudes.current[id] = amplitude;
      const phase = index * 2.1; // pumps should not shake in step
      root.position.set(
        rest.x + amplitude * Math.sin(t * 71 + phase),
        rest.y + amplitude * 0.6 * Math.sin(t * 93 + phase),
        rest.z,
      );
    });
  });

  const selected = pumps.find((p) => p.id === selectedId);

  const handleClick = (event) => {
    event.stopPropagation();
    if (event.delta > 4) return; // the user was rotating the view
    onSelect(findPumpId(event.object));
  };

  return (
    <>
      <hemisphereLight args={['#ffffff', '#5b636b', 1.4]} />
      <directionalLight position={[5, 8, 6]} intensity={1.8} />
      <primitive object={model} onClick={handleClick} />
      {selected && (
        <mesh position={selected.ring.position} rotation={[-Math.PI / 2, 0, 0]}>
          <ringGeometry args={[selected.ring.radius, selected.ring.radius * 1.12, 48]} />
          <meshBasicMaterial color="#1f6feb" />
        </mesh>
      )}
      <OrbitControls makeDefault enableDamping maxPolarAngle={Math.PI / 2.05} />
      <FrameModel model={model} />
      {showFps && <Stats />}
    </>
  );
}
