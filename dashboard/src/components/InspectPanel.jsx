import { useEffect, useState } from 'react';
import { STATUS_COLORS, formatReading, normalizeStatus } from '../lib/status.js';
import { SENSORS, WINDOWS_MINUTES } from '../lib/statsClient.js';

const REFRESH_MS = 5000;

export default function InspectPanel({ machineId, data = {}, getStats, simulated, onClose }) {
  const [sensor, setSensor] = useState('vibration');
  const [minutes, setMinutes] = useState(5);
  const [result, setResult] = useState({});
  const key = `${machineId}|${sensor}|${minutes}`;

  useEffect(() => {
    const controller = new AbortController();
    let timer;
    async function load() {
      try {
        const stats = await getStats({ machineId, sensor, minutes, signal: controller.signal });
        if (!controller.signal.aborted) setResult({ key, stats });
      } catch (error) {
        if (!controller.signal.aborted) setResult({ key, error: error.message });
      }
      // Schedule after completion so slow requests never pile up.
      if (!controller.signal.aborted) timer = setTimeout(load, REFRESH_MS);
    }
    load();
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [key, machineId, sensor, minutes, getStats]);

  const status = normalizeStatus(data.status);
  // Never show one machine's numbers under another machine's name.
  const current = result.key === key ? result : {};
  const { stats, error } = current;
  const unit = SENSORS[sensor];

  return (
    <section className="panel" aria-label={`${machineId} details`}>
      <header>
        <h2>{machineId}</h2>
        <span className="badge" style={{ borderColor: STATUS_COLORS[status] }}>{status}</span>
        <button type="button" onClick={onClose}>Close</button>
      </header>
      <p>
        Current ({simulated ? 'demo' : 'live'}) · Vibration: {formatReading(data.vibration)} · Temperature: {formatReading(data.temperature, ' °C')}
      </p>
      {data.lastAlert && (
        <p className="error">
          Latest Alert [{data.lastAlert.severity}]: {data.lastAlert.message}
        </p>
      )}
      <div className="query">
        <label>
          Sensor{' '}
          <select value={sensor} onChange={(e) => setSensor(e.target.value)}>
            {Object.keys(SENSORS).map((s) => <option key={s}>{s}</option>)}
          </select>
        </label>
        <label>
          Window{' '}
          <select value={minutes} onChange={(e) => setMinutes(Number(e.target.value))}>
            {WINDOWS_MINUTES.map((m) => <option key={m} value={m}>last {m} min</option>)}
          </select>
        </label>
      </div>
      {error && <p role="alert" className="error">{error}</p>}
      {!error && !stats && <p>Loading statistics…</p>}
      {stats?.count === 0 && <p>No readings in this window.</p>}
      {stats?.count > 0 && (
        <dl>
          {['max', 'min', 'sum', 'average', 'count'].map((name) => (
            <div key={name}>
              <dt>{name}</dt>
              <dd>{name === 'count' ? stats.count : formatReading(stats[name], unit)}</dd>
            </div>
          ))}
        </dl>
      )}
      {stats?.toUtc && <p className="note">Data up to {new Date(stats.toUtc).toLocaleTimeString()}.</p>}
      {simulated && <p className="note">Simulated statistics (no backend connected).</p>}
    </section>
  );
}
