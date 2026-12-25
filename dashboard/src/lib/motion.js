// M6 animation maths. Vibration is in m/s²; levels follow the simulator's CIRA
// calibration (idle about 0.6, normal running about 34.5).
export const IDLE_VIBRATION = 1;
export const FULL_SCALE_VIBRATION = 70;
export const MAX_SHAKE = 0.035; // scene units
export const IMPELLER_SPEED = 2 * Math.PI * 1.2; // radians per second, visual only

/** A pump turns only while it is online and reading above idle. */
export function isRunning({ status, vibration } = {}) {
  return status !== 'SensorOffline' && Number.isFinite(vibration) && vibration > IDLE_VIBRATION;
}

/** Shake distance. Squared so that faults stand out from normal running. */
export function shakeAmplitude(data = {}) {
  if (!isRunning(data)) return 0;
  const level = (data.vibration - IDLE_VIBRATION) / (FULL_SCALE_VIBRATION - IDLE_VIBRATION);
  return MAX_SHAKE * Math.min(level, 1) ** 2;
}
