import { describe, expect, it } from 'vitest';
import { formatUserBadgeLabel, getNavigationForRole, isDemoModeEnabled } from '../src/App.jsx';
import { ROLE_QUICK_EMAILS, getDemoEmailForRole } from '../src/components/LoginView.jsx';
import { buildPredictionsCsv } from '../src/components/PredictionLogView.jsx';
import { fetchAlertHistory } from '../src/lib/apiClient.js';
import { createHttpStatsClient } from '../src/lib/statsClient.js';
import { STATUS_COLORS, formatScore } from '../src/lib/status.js';

describe('SRS compliance frontend helpers', () => {
  it('gates demo mode strictly behind ?demo=1', () => {
    expect(isDemoModeEnabled('')).toBe(false);
    expect(isDemoModeEnabled('?foo=bar')).toBe(false);
    expect(isDemoModeEnabled('?demo=1')).toBe(true);
  });

  it('createHttpStatsClient targets explicit baseUrl and attaches Bearer token', async () => {
    let seenUrl;
    let seenAuth;
    const getStats = createHttpStatsClient({
      baseUrl: 'http://127.0.0.1:5050/',
      getToken: () => 'jwt-token-123',
      fetchImpl: async (u, init) => {
        seenUrl = u;
        seenAuth = init?.headers?.Authorization;
        return { ok: true, status: 200, json: async () => ({ count: 2, min: 10, max: 20, sum: 30 }) };
      },
    });

    const stats = await getStats({ machineId: 'pump1', sensor: 'vibration', minutes: 5 });
    expect(seenUrl).toBe('http://127.0.0.1:5050/api/machines/pump1/stats?sensor=vibration&minutes=5');
    expect(seenAuth).toBe('Bearer jwt-token-123');
    expect(stats.average).toBe(15);
  });

  it('fetchAlertHistory surfaces 503 error instead of returning empty array', async () => {
    await expect(
      fetchAlertHistory(
        'http://127.0.0.1:5050',
        'tok',
        { machine: 'pump1', alertType: 'threshold' },
        undefined,
        async () => ({
          ok: false,
          status: 503,
          text: async () => JSON.stringify({ error: 'Alert database is currently unavailable.' }),
        }),
      ),
    ).rejects.toThrow('Alert database is currently unavailable.');
  });

  it('enforces strict V21 role-filtered navigation without cross-role leakage', () => {
    expect(getNavigationForRole('Operator').map((n) => n.label)).toEqual([
      'Overview',
      'Live Telemetry',
      'Window Queries',
      'Live Alerts',
    ]);
    expect(getNavigationForRole('Maintenance Engineer').map((n) => n.label)).toEqual([
      'Overview',
      'Failure Risk',
      'Telemetry Trends',
      'Prediction Log',
      'Alert History',
    ]);
    expect(getNavigationForRole('Admin').map((n) => n.label)).toEqual([
      'Manage Users',
      'Configure Thresholds',
    ]);
    expect(getNavigationForRole(undefined)).toEqual([]);
  });

  it('deduplicates user badge when name equals role and exports predictions CSV', () => {
    expect(formatUserBadgeLabel({ name: 'Maintenance Engineer', role: 'Maintenance Engineer' })).toBe(
      'Maintenance Engineer',
    );
    expect(formatUserBadgeLabel({ name: 'Plant Operator', role: 'Operator' })).toBe(
      'Plant Operator · Operator',
    );
    const csv = buildPredictionsCsv([
      {
        predictionId: 12,
        machineId: 'pump1',
        windowEndUtc: '2026-12-28T10:00:00Z',
        score: 0.5123,
        isAnomaly: true,
        riskLevel: 'Warning',
        modelVersion: 'lstm-ae-v1',
      },
    ]);
    expect(csv).toContain('prediction_id,machine_id,window_end_utc,anomaly_score,is_anomaly,risk_level,model_version');
    expect(csv).toContain('12,pump1,2026-12-28T10:00:00Z,0.5123,true,Warning,lstm-ae-v1');
  });

  it('keeps V21 semantic machine colors accurate (Normal emerald green, never blue) and formats scores', () => {
    expect(STATUS_COLORS).toEqual({
      Normal: '#10B981',
      Warning: '#F59E0B',
      Critical: '#EF4444',
      SensorOffline: '#64748B',
    });
    expect(formatScore(0.123456)).toBe('0.1235');
    expect(formatScore(undefined)).toBe('—');
  });

  it('role quick-select populates demo emails only and stores zero password fields', () => {
    expect(getDemoEmailForRole('Operator')).toBe('operator@forgeguard.local');
    expect(getDemoEmailForRole('Maintenance Engineer')).toBe('engineer@forgeguard.local');
    expect(getDemoEmailForRole('Admin')).toBe('admin@forgeguard.local');
    for (const entry of ROLE_QUICK_EMAILS) {
      expect(Object.keys(entry)).toEqual(['role', 'email']);
    }
  });
});
