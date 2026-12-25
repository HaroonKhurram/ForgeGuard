import { describe, expect, it } from 'vitest';
import { formatReading, isFaulty, normalizeStatus } from '../src/lib/status.js';
import { hasWebGL } from '../src/lib/webgl.js';

describe('status helpers', () => {
  it('never shows unknown status as healthy', () => {
    expect(normalizeStatus(undefined)).toBe('SensorOffline');
    expect(normalizeStatus('toString')).toBe('SensorOffline');
    expect(normalizeStatus('Critical')).toBe('Critical');
  });
  it('flags only Warning and Critical as faulty', () => {
    expect(['Normal', 'Warning', 'Critical', 'SensorOffline'].filter(isFaulty)).toEqual(['Warning', 'Critical']);
  });
  it('handles missing readings', () => {
    expect(formatReading(undefined)).toBe('—');
    expect(formatReading(1.234, ' °C')).toBe('1.23 °C');
  });
  it('reports no WebGL when a context cannot be created', () => {
    expect(hasWebGL({ createElement: () => ({ getContext: () => null }) })).toBe(false);
    expect(hasWebGL(undefined)).toBe(false);
  });
});
