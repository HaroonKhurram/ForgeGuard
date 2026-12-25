import { useEffect, useMemo, useState } from 'react';
import DigitalTwin from './components/DigitalTwin.jsx';
import { createHttpStatsClient, mockStats } from './lib/statsClient.js';
import { MACHINE_IDS, STATUS_COLORS } from './lib/status.js';
import {
  applyAlertEvent,
  applyMachineStatusEvent,
  applyTelemetryEvent,
  connectTelemetryHub,
} from './lib/telemetryClient.js';

const DEFAULT_API_TARGET = import.meta.env.VITE_API_TARGET || '';

const INITIAL_MACHINES = {
  pump1: { status: 'Normal', vibration: 0.42, temperature: 48.1 },
  pump2: { status: 'Warning', vibration: 1.37, temperature: 61.5 },
  pump3: { status: 'SensorOffline' },
};

const CONNECTION_LABELS = {
  simulated: 'Demo Mode (simulated data)',
  connecting: 'Connecting to SignalR…',
  connected: 'Live · SignalR Connected',
  reconnecting: 'Reconnecting to SignalR…',
  disconnected: 'SignalR Disconnected',
  error: 'SignalR Unavailable',
};

export default function App() {
  const [liveEnabled, setLiveEnabled] = useState(Boolean(DEFAULT_API_TARGET));
  const [backendUrl, setBackendUrl] = useState(DEFAULT_API_TARGET || 'http://127.0.0.1:5050');
  const [connectionState, setConnectionState] = useState(DEFAULT_API_TARGET ? 'connecting' : 'simulated');
  const [connectionError, setConnectionError] = useState('');
  const [state, setState] = useState({ machines: INITIAL_MACHINES, alerts: [] });

  useEffect(() => {
    if (!liveEnabled) {
      setConnectionState('simulated');
      setConnectionError('');
      return undefined;
    }

    const base = DEFAULT_API_TARGET ? '' : backendUrl.replace(/\/+$/, '');
    const hubUrl = `${base}/hubs/telemetry`;

    return connectTelemetryHub({
      url: hubUrl,
      onTelemetry: (payload) =>
        setState((prev) => ({ ...prev, machines: applyTelemetryEvent(prev.machines, payload) })),
      onStatus: (payload) =>
        setState((prev) => ({ ...prev, machines: applyMachineStatusEvent(prev.machines, payload) })),
      onAlert: (payload) =>
        setState((prev) => applyAlertEvent(prev, payload)),
      onConnectionChange: (nextState, errMsg = '') => {
        setConnectionState(nextState);
        setConnectionError(errMsg);
      },
    });
  }, [liveEnabled, backendUrl]);

  const getStats = useMemo(() => {
    if (!liveEnabled) return mockStats;
    const baseUrl = DEFAULT_API_TARGET ? '' : backendUrl.replace(/\/+$/, '');
    return createHttpStatsClient(baseUrl);
  }, [liveEnabled, backendUrl]);

  const setDemoStatus = (id, status) =>
    setState((prev) => ({
      ...prev,
      machines: { ...prev.machines, [id]: { ...prev.machines[id], status } },
    }));

  const mlStates = Object.values(state.machines)
    .map((m) => m.mlServiceOnline)
    .filter((v) => typeof v === 'boolean');
  const mlOnline = mlStates.length > 0 ? mlStates.every(Boolean) : null;

  return (
    <main>
      <header className="topbar">
        <h1>ForgeGuard Digital Twin</h1>
        <div className="conn-bar">
          <span className={`conn-pill conn-${connectionState}`}>
            {CONNECTION_LABELS[connectionState] ?? connectionState}
          </span>
          {mlOnline !== null && (
            <span className={`conn-pill ${mlOnline ? 'conn-connected' : 'conn-reconnecting'}`}>
              {mlOnline ? 'ML Service: Online' : 'ML Service: Offline (Threshold Fallback)'}
            </span>
          )}
        </div>
      </header>

      <DigitalTwin
        machines={state.machines}
        getStats={getStats}
        simulated={!liveEnabled}
      />

      <section className="live-controls">
        <label>
          Backend URL{' '}
          <input
            type="url"
            value={backendUrl}
            disabled={liveEnabled}
            onChange={(e) => setBackendUrl(e.target.value)}
            placeholder="http://127.0.0.1:5050"
          />
        </label>
        <button type="button" onClick={() => setLiveEnabled((v) => !v)}>
          {liveEnabled ? 'Switch to Demo Mode' : 'Connect Live (SignalR)'}
        </button>
        {connectionError && <span className="error" role="alert">{connectionError}</span>}
      </section>

      {!liveEnabled && (
        <fieldset className="demo">
          <legend>Demo status controls (simulated data)</legend>
          {MACHINE_IDS.map((id) => (
            <label key={id}>
              {id}
              <select
                value={state.machines[id].status}
                onChange={(e) => setDemoStatus(id, e.target.value)}
              >
                {Object.keys(STATUS_COLORS).map((s) => (
                  <option key={s}>{s}</option>
                ))}
              </select>
            </label>
          ))}
        </fieldset>
      )}

      {state.alerts.length > 0 && (
        <section className="panel" aria-label="Live alerts">
          <h2>Recent Live Alerts</h2>
          <ul className="alert-list">
            {state.alerts.slice(0, 6).map((a) => (
              <li key={a.alertId}>
                <strong>{a.deviceId}</strong> [{a.severity}] {a.message}{' '}
                <span className="note">({new Date(a.createdAt).toLocaleTimeString()})</span>
              </li>
            ))}
          </ul>
        </section>
      )}
    </main>
  );
}
