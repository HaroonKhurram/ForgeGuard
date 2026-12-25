import { describe, expect, it } from 'vitest';
import {
  applyAlertEvent,
  applyMachineStatusEvent,
  applyTelemetryEvent,
} from '../src/lib/telemetryClient.js';

const baseMachines = {
  pump1: { status: 'Normal', vibration: 0.4, temperature: 45 },
  pump2: { status: 'Warning', vibration: 1.2, temperature: 60 },
  pump3: { status: 'SensorOffline' },
};

describe('telemetryClient state reducers', () => {
  it('maps TelemetryReceived temp -> temperature and restores SensorOffline to Normal', () => {
    const next = applyTelemetryEvent(baseMachines, {
      device_id: 'pump3',
      time: '2026-12-25T15:00:00Z',
      vibration: 34.5,
      temp: 39.2,
    });

    expect(next.pump3.status).toBe('Normal');
    expect(next.pump3.vibration).toBe(34.5);
    expect(next.pump3.temperature).toBe(39.2);
    expect(next.pump3.lastSeen).toBe('2026-12-25T15:00:00Z');
  });

  it('ignores unknown device_id in telemetry events', () => {
    const next = applyTelemetryEvent(baseMachines, {
      device_id: 'pump99',
      vibration: 1.0,
      temp: 20.0,
    });
    expect(next).toBe(baseMachines);
  });

  it('updates machine status, anomalyScore, and mlServiceOnline from MachineStatusChanged', () => {
    const next = applyMachineStatusEvent(baseMachines, {
      device_id: 'pump1',
      status: 'Critical',
      anomaly_score: 0.94,
      ml_service_online: false,
      updated_at: '2026-12-25T15:01:00Z',
    });

    expect(next.pump1.status).toBe('Critical');
    expect(next.pump1.anomalyScore).toBe(0.94);
    expect(next.pump1.mlServiceOnline).toBe(false);
  });

  it('records AlertRaised on machine and caps alert list at 20', () => {
    let state = { machines: baseMachines, alerts: [] };
    for (let i = 0; i < 25; i++) {
      state = applyAlertEvent(state, {
        alert_id: `a-${i}`,
        device_id: 'pump2',
        sensor_type: 'vibration',
        alert_type: 'threshold',
        severity: 'Critical',
        message: `Spike #${i}`,
        created_at: '2026-12-25T15:02:00Z',
      });
    }

    expect(state.alerts).toHaveLength(20);
    expect(state.alerts[0].alertId).toBe('a-24');
    expect(state.machines.pump2.lastAlert.message).toBe('Spike #24');
  });
});
