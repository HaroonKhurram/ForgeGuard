import { useEffect, useMemo, useRef } from 'react';
import { useFrame } from '@react-three/fiber';
import * as THREE from 'three';
import { STATUS_COLORS, isFaulty, normalizeStatus } from '../lib/status.js';
import { IMPELLER_SPEED, isRunning, shakeAmplitude } from '../lib/motion.js';

function PumpLabelSprite({ id, statusHex, selected }) {
  const texture = useMemo(() => {
    const canvas = document.createElement('canvas');
    canvas.width = 256;
    canvas.height = 76;
    const ctx = canvas.getContext('2d');
    if (ctx) {
      const r = 30;
      const x = 10;
      const y = 8;
      const w = 236;
      const h = 60;

      ctx.beginPath();
      ctx.roundRect(x, y, w, h, r);
      ctx.fillStyle = selected ? 'rgba(30, 58, 138, 0.94)' : 'rgba(15, 23, 42, 0.88)';
      ctx.fill();
      ctx.lineWidth = 3;
      ctx.strokeStyle = selected ? '#60A5FA' : 'rgba(255, 255, 255, 0.24)';
      ctx.stroke();

      // Status dot
      ctx.beginPath();
      ctx.arc(54, 38, 10, 0, Math.PI * 2);
      ctx.fillStyle = statusHex;
      ctx.fill();

      // Label text
      ctx.font = '700 28px Inter, Segoe UI, Arial, sans-serif';
      ctx.fillStyle = '#F8FAFC';
      ctx.textBaseline = 'middle';
      ctx.fillText(id, 78, 39);
    }
    const tex = new THREE.CanvasTexture(canvas);
    tex.colorSpace = THREE.SRGBColorSpace;
    tex.needsUpdate = true;
    return tex;
  }, [id, statusHex, selected]);

  useEffect(() => () => texture.dispose(), [texture]);

  return (
    <sprite position={[0, 0.14, 0.86]} scale={[1.05, 0.31, 1]}>
      <spriteMaterial map={texture} transparent depthTest={false} />
    </sprite>
  );
}

const FIN_ANGLES = Array.from({ length: 12 }, (_, i) => (i / 12) * Math.PI * 2);
const BLADE_ANGLES = Array.from({ length: 6 }, (_, i) => (i / 6) * Math.PI * 2);
const STUD_ANGLES = Array.from({ length: 8 }, (_, i) => (i / 8) * Math.PI * 2);

/**
 * Multi-part solid PBR centrifugal pump skid assembly.
 * Preserves logical group name (`pump1`..`pump3`) and rotating `${id}_impeller` node.
 */
export default function IndustrialPump({
  id,
  position = [0, 0, 0],
  data = {},
  selected = false,
  hovered = false,
  onSelect,
  onHoverChange,
  phaseIndex = 0,
}) {
  const rootRef = useRef();
  const impellerRef = useRef();
  const beaconMatRef = useRef();
  const ampRef = useRef(0);

  const status = normalizeStatus(data.status);
  const statusHex = STATUS_COLORS[status];
  const offline = status === 'SensorOffline';

  const reducedMotion = useMemo(
    () => globalThis.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false,
    [],
  );

  // M4/M6 animation loop without React re-renders
  useFrame(({ clock }, delta) => {
    const step = Math.min(delta, 0.1);
    const t = clock.elapsedTime;

    if (!reducedMotion && impellerRef.current && isRunning({ ...data, status })) {
      impellerRef.current.rotation.x += IMPELLER_SPEED * step;
    }

    if (rootRef.current) {
      const targetAmp = reducedMotion ? 0 : shakeAmplitude({ ...data, status });
      ampRef.current = THREE.MathUtils.damp(ampRef.current, targetAmp, 6, step);
      const a = ampRef.current;
      const phase = phaseIndex * 2.1;
      rootRef.current.position.set(
        a * Math.sin(t * 71 + phase),
        a * 0.6 * Math.sin(t * 93 + phase),
        0,
      );
    }

    if (beaconMatRef.current) {
      const pulse = (Math.sin(t * 4.5) + 1) / 2;
      beaconMatRef.current.emissive.set(statusHex);
      beaconMatRef.current.emissiveIntensity = offline
        ? 0.08
        : isFaulty(status)
          ? 0.55 + pulse * 0.95
          : selected
            ? 0.75
            : 0.45;
    }
  });

  const handleClick = (e) => {
    e.stopPropagation();
    if (e.delta > 4) return;
    onSelect?.(id);
  };

  return (
    <group position={position}>
      {/* Soft grounding contact-shadow disc beneath the skid */}
      <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, 0.004, 0]} receiveShadow>
        <planeGeometry args={[2.1, 1.35]} />
        <meshBasicMaterial color="#060D21" transparent opacity={0.42} depthWrite={false} />
      </mesh>

      {/* Selection ring (M5) */}
      {selected && (
        <group position={[0, 0.015, 0]}>
          <mesh rotation={[-Math.PI / 2, 0, 0]}>
            <ringGeometry args={[1.08, 1.18, 64]} />
            <meshBasicMaterial color="#3B82F6" />
          </mesh>
          <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, 0.002, 0]}>
            <ringGeometry args={[1.22, 1.26, 64]} />
            <meshBasicMaterial color="#93C5FD" transparent opacity={0.85} />
          </mesh>
        </group>
      )}

      {/* Main animated pump assembly */}
      <group
        ref={rootRef}
        name={id}
        onClick={handleClick}
        onPointerOver={(e) => {
          e.stopPropagation();
          onHoverChange?.(id);
        }}
        onPointerOut={(e) => {
          e.stopPropagation();
          onHoverChange?.(null);
        }}
      >
        {/* 1. Heavy Skid Baseplate + Isolation Feet + Corner Bolts */}
        <group position={[0, 0.08, 0]}>
          <mesh castShadow receiveShadow>
            <boxGeometry args={[1.78, 0.1, 0.96]} />
            <meshStandardMaterial color="#1E293B" metalness={0.48} roughness={0.58} />
          </mesh>
          {/* Upper machined mounting deck */}
          <mesh position={[0, 0.06, 0]} castShadow receiveShadow>
            <boxGeometry args={[1.64, 0.03, 0.84]} />
            <meshStandardMaterial color="#273449" metalness={0.55} roughness={0.48} />
          </mesh>
          {/* 4 Rubber isolation feet + corner hex bolts */}
          {[
            [-0.78, -0.38],
            [0.78, -0.38],
            [-0.78, 0.38],
            [0.78, 0.38],
          ].map(([bx, bz], i) => (
            <group key={i} position={[bx, 0, bz]}>
              <mesh position={[0, -0.06, 0]} castShadow>
                <cylinderGeometry args={[0.07, 0.08, 0.04, 16]} />
                <meshStandardMaterial color="#0F172A" metalness={0.15} roughness={0.85} />
              </mesh>
              <mesh position={[0, 0.075, 0]} castShadow>
                <cylinderGeometry args={[0.032, 0.032, 0.04, 6]} />
                <meshStandardMaterial color="#CBD5E1" metalness={0.88} roughness={0.24} />
              </mesh>
            </group>
          ))}
        </group>

        {/* 2. Electric Drive Motor (Left Side) */}
        <group position={[-0.42, 0.46, 0]}>
          {/* Main cylindrical motor barrel */}
          <mesh rotation={[0, 0, Math.PI / 2]} castShadow receiveShadow>
            <cylinderGeometry args={[0.27, 0.27, 0.68, 28]} />
            <meshStandardMaterial color="#334155" metalness={0.65} roughness={0.4} />
          </mesh>
          {/* Front & rear rounded end bells */}
          <mesh position={[-0.36, 0, 0]} rotation={[0, 0, Math.PI / 2]} castShadow>
            <cylinderGeometry args={[0.22, 0.265, 0.08, 24]} />
            <meshStandardMaterial color="#1E293B" metalness={0.55} roughness={0.48} />
          </mesh>
          <mesh position={[0.36, 0, 0]} rotation={[0, 0, Math.PI / 2]} castShadow>
            <cylinderGeometry args={[0.265, 0.21, 0.08, 24]} />
            <meshStandardMaterial color="#1E293B" metalness={0.55} roughness={0.48} />
          </mesh>
          {/* Radial cooling fins */}
          {FIN_ANGLES.map((angle, idx) => (
            <mesh
              key={idx}
              position={[0, Math.sin(angle) * 0.265, Math.cos(angle) * 0.265]}
              rotation={[angle, 0, 0]}
              castShadow
            >
              <boxGeometry args={[0.56, 0.035, 0.018]} />
              <meshStandardMaterial color="#475569" metalness={0.7} roughness={0.36} />
            </mesh>
          ))}
          {/* Top electrical terminal box + lifting eyebolt */}
          <mesh position={[0.04, 0.31, 0]} castShadow>
            <boxGeometry args={[0.22, 0.14, 0.22]} />
            <meshStandardMaterial color="#1E293B" metalness={0.5} roughness={0.5} />
          </mesh>
          <mesh position={[-0.18, 0.31, 0]} rotation={[0, Math.PI / 2, 0]} castShadow>
            <torusGeometry args={[0.045, 0.014, 12, 24]} />
            <meshStandardMaterial color="#CBD5E1" metalness={0.9} roughness={0.22} />
          </mesh>
          {/* Motor mounting feet */}
          <mesh position={[0, -0.26, 0]} castShadow receiveShadow>
            <boxGeometry args={[0.54, 0.14, 0.5]} />
            <meshStandardMaterial color="#1E293B" metalness={0.5} roughness={0.55} />
          </mesh>
        </group>

        {/* 3. Bearing Pedestal + Machined Shaft & Coupling Guard */}
        <group position={[0.08, 0.46, 0]}>
          {/* Coupling & machined shaft */}
          <mesh rotation={[0, 0, Math.PI / 2]} castShadow>
            <cylinderGeometry args={[0.052, 0.052, 0.46, 20]} />
            <meshStandardMaterial color="#CBD5E1" metalness={0.9} roughness={0.2} />
          </mesh>
          <mesh position={[-0.08, 0, 0]} rotation={[0, 0, Math.PI / 2]} castShadow>
            <cylinderGeometry args={[0.105, 0.105, 0.14, 20]} />
            <meshStandardMaterial color="#94A3B8" metalness={0.85} roughness={0.26} />
          </mesh>
          {/* Bearing pedestal housing */}
          <mesh position={[0.08, -0.15, 0]} castShadow receiveShadow>
            <boxGeometry args={[0.22, 0.38, 0.32]} />
            <meshStandardMaterial color="#1E293B" metalness={0.55} roughness={0.48} />
          </mesh>
          {/* Compact Status Beacon Collar mounted on bearing housing */}
          <mesh position={[0.08, 0.09, 0]} castShadow>
            <cylinderGeometry args={[0.055, 0.065, 0.04, 20]} />
            <meshStandardMaterial color="#334155" metalness={0.8} roughness={0.25} />
          </mesh>
          <mesh position={[0.08, 0.135, 0]}>
            <cylinderGeometry args={[0.044, 0.048, 0.065, 20]} />
            <meshStandardMaterial
              ref={beaconMatRef}
              color={statusHex}
              emissive={statusHex}
              emissiveIntensity={0.6}
              roughness={0.2}
              metalness={0.1}
            />
          </mesh>
        </group>

        {/* 4. Sculpted Volute Scroll Pump Casing + Flanges (LIVE M4 STATUS ENAMEL) */}
        <group position={[0.42, 0.46, 0]}>
          {/* Solid volute housing drum */}
          <mesh rotation={[0, 0, Math.PI / 2]} castShadow receiveShadow>
            <cylinderGeometry args={[0.31, 0.31, 0.24, 32]} />
            <meshPhysicalMaterial
              color={statusHex}
              metalness={offline ? 0.25 : 0.34}
              roughness={offline ? 0.65 : 0.28}
              clearcoat={offline ? 0.05 : 0.48}
              clearcoatRoughness={0.22}
              emissive={hovered ? statusHex : '#000000'}
              emissiveIntensity={hovered ? 0.12 : 0}
            />
          </mesh>
          {/* Sculpted outer volute torus rim */}
          <mesh rotation={[0, Math.PI / 2, 0]} castShadow receiveShadow>
            <torusGeometry args={[0.28, 0.085, 16, 36]} />
            <meshPhysicalMaterial
              color={statusHex}
              metalness={offline ? 0.25 : 0.34}
              roughness={offline ? 0.65 : 0.28}
              clearcoat={offline ? 0.05 : 0.48}
              clearcoatRoughness={0.22}
            />
          </mesh>
          {/* Casing pedestal support */}
          <mesh position={[0, -0.26, 0]} castShadow receiveShadow>
            <boxGeometry args={[0.24, 0.22, 0.34]} />
            <meshStandardMaterial color="#1E293B" metalness={0.52} roughness={0.52} />
          </mesh>
          {/* Bolted casing studs */}
          {STUD_ANGLES.map((a, idx) => (
            <mesh
              key={idx}
              position={[0.13, Math.sin(a) * 0.23, Math.cos(a) * 0.23]}
              rotation={[0, 0, Math.PI / 2]}
              castShadow
            >
              <cylinderGeometry args={[0.018, 0.018, 0.03, 6]} />
              <meshStandardMaterial color="#CBD5E1" metalness={0.9} roughness={0.22} />
            </mesh>
          ))}

          {/* Vertical discharge pipe + bolted top flange */}
          <mesh position={[0, 0.32, 0]} castShadow receiveShadow>
            <cylinderGeometry args={[0.105, 0.125, 0.34, 24]} />
            <meshPhysicalMaterial
              color={statusHex}
              metalness={offline ? 0.25 : 0.34}
              roughness={offline ? 0.65 : 0.28}
              clearcoat={offline ? 0.05 : 0.45}
            />
          </mesh>
          <mesh position={[0, 0.49, 0]} castShadow receiveShadow>
            <cylinderGeometry args={[0.17, 0.17, 0.045, 24]} />
            <meshStandardMaterial color="#CBD5E1" metalness={0.86} roughness={0.24} />
          </mesh>
          <mesh position={[0, 0.515, 0]}>
            <cylinderGeometry args={[0.095, 0.095, 0.01, 24]} />
            <meshStandardMaterial color="#0F172A" metalness={0.2} roughness={0.8} />
          </mesh>

          {/* Horizontal suction nozzle + bolted front flange */}
          <mesh position={[0.19, 0, 0]} rotation={[0, 0, Math.PI / 2]} castShadow>
            <cylinderGeometry args={[0.13, 0.14, 0.14, 24]} />
            <meshStandardMaterial color="#94A3B8" metalness={0.85} roughness={0.26} />
          </mesh>
          <mesh position={[0.26, 0, 0]} rotation={[0, 0, Math.PI / 2]} castShadow>
            <cylinderGeometry args={[0.175, 0.175, 0.04, 24]} />
            <meshStandardMaterial color="#CBD5E1" metalness={0.88} roughness={0.22} />
          </mesh>

          {/* 5. Rotating Multi-Blade Impeller (`${id}_impeller`) */}
          <group ref={impellerRef} name={`${id}_impeller`} position={[0.31, 0, 0]}>
            <mesh rotation={[0, 0, Math.PI / 2]} castShadow>
              <cylinderGeometry args={[0.055, 0.065, 0.07, 20]} />
              <meshStandardMaterial color="#E2E8F0" metalness={0.9} roughness={0.18} />
            </mesh>
            {BLADE_ANGLES.map((angle, idx) => (
              <mesh
                key={idx}
                position={[0, Math.sin(angle) * 0.085, Math.cos(angle) * 0.085]}
                rotation={[angle, 0.25, 0]}
                castShadow
              >
                <boxGeometry args={[0.025, 0.11, 0.022]} />
                <meshStandardMaterial color="#CBD5E1" metalness={0.9} roughness={0.2} />
              </mesh>
            ))}
          </group>
        </group>
      </group>

      {/* Reliable WebGL micro-label chip in front of each skid */}
      <PumpLabelSprite id={id} statusHex={statusHex} selected={selected} />
    </group>
  );
}
