import { useEffect, useLayoutEffect, useMemo, useRef } from 'react';
import { useThree } from '@react-three/fiber';
import { OrbitControls, useGLTF } from '@react-three/drei';
import * as THREE from 'three';
import { MACHINE_IDS, STATUS_COLORS, normalizeStatus } from '../lib/status.js';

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
      return { id, root, materials };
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

export default function PumpScene({ modelUrl, machines }) {
  const { model, pumps } = usePumpModel(modelUrl);

  useEffect(() => {
    for (const { id, materials } of pumps) {
      const color = STATUS_COLORS[normalizeStatus(machines[id]?.status)];
      for (const material of materials) material.color.set(color);
    }
  }, [pumps, machines]);

  return (
    <>
      <hemisphereLight args={['#ffffff', '#5b636b', 1.4]} />
      <directionalLight position={[5, 8, 6]} intensity={1.8} />
      <primitive object={model} />
      <OrbitControls makeDefault enableDamping maxPolarAngle={Math.PI / 2.05} />
      <FrameModel model={model} />
    </>
  );
}
