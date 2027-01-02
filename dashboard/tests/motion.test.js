import { describe, expect, it } from 'vitest';
import { FULL_SCALE_VIBRATION, MAX_SHAKE, isRunning, shakeAmplitude } from '../src/lib/motion.js';

const at = (vibration, status = 'Normal') => ({ status, vibration });

describe('isRunning', () => {
  it('is false when offline, idle or without a reading', () => {
    expect(isRunning(at(35, 'SensorOffline'))).toBe(false);
    expect(isRunning(at(0.6))).toBe(false);
    expect(isRunning(at(undefined))).toBe(false);
    expect(isRunning(at(NaN))).toBe(false);
    expect(isRunning(undefined)).toBe(false);
  });
  it('is true above idle', () => expect(isRunning(at(34.5))).toBe(true));
});

describe('shakeAmplitude', () => {
  it('grows with vibration', () => {
    expect(shakeAmplitude(at(55))).toBeGreaterThan(shakeAmplitude(at(34.5)));
    expect(shakeAmplitude(at(34.5))).toBeGreaterThan(0);
  });
  it('is zero when not running', () => expect(shakeAmplitude(at(50, 'SensorOffline'))).toBe(0));
  it('is capped', () => expect(shakeAmplitude(at(FULL_SCALE_VIBRATION * 10))).toBe(MAX_SHAKE));
});
