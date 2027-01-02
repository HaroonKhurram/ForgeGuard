import { useEffect, useState } from 'react';
import { formatReading, normalizeStatus } from '../lib/status.js';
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
      if (!controller.signal.aborted) timer = setTimeout(load, REFRESH_MS);
    }
    load();
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [key, machineId, sensor, minutes, getStats]);

  const status = normalizeStatus(data.status);
  const current = result.key === key ? result : {};
  const { stats, error } = current;
  const unit = SENSORS[sensor];

  return (
    <section className="inspect-card" aria-label={`${machineId} details`}>
      <div className="inspect-header">
        <h3>Inspect · {machineId}</h3>
        <span className={`status-pill status-${status}`}>
          <span className="status-dot" aria-hidden="true" />
          {status}
        </span>
        <span className="note tabular">
          Live ({simulated ? 'demo' : 'stream'}) · Vib {formatReading(data.vibration, ' m/s²')} · Temp{' '}
          {formatReading(data.temperature, ' °C')}
        </span>
        <div className="controls-inline inspect-close">
          <label>
            Sensor
            <select
              className="control-select"
              value={sensor}
              onChange={(e) => setSensor(e.target.value)}
            >
              {Object.keys(SENSORS).map((s) => (
                <option key={s} value={s}>
                  {s}
                </option>
              ))}
            </select>
          </label>
          <label>
            Window
            <select
              className="control-select"
              value={minutes}
              onChange={(e) => setMinutes(Number(e.target.value))}
            >
              {WINDOWS_MINUTES.map((m) => (
                <option key={m} value={m}>
                  Last {m} min
                </option>
              ))}
            </select>
          </label>
          <button type="button" className="btn-secondary" onClick={onClose}>
            Close
          </button>
        </div>
      </div>

      {data.lastAlert && (
        <div className="alert-banner alert-banner-warn">
          <span>
            Latest Alert [{data.lastAlert.severity}]: {data.lastAlert.message}
          </span>
        </div>
      )}

      {error && (
        <div role="alert" className="alert-banner alert-banner-error">
          <span>{error}</span>
        </div>
      )}
      {!error && !stats && <p className="note">Loading Segment Tree statistics…</p>}
      {stats?.count === 0 && <p className="note">No readings in this window.</p>}
      {stats?.count > 0 && (
        <dl className="stats-tiles" style={{ margin: 0 }}>
          {['max', 'min', 'sum', 'average', 'count'].map((name) => (
            <div key={name} className="stat-tile">
              <dt>{name === 'average' ? 'AVG' : name.toUpperCase()}</dt>
              <dd>{name === 'count' ? stats.count : formatReading(stats[name], unit)}</dd>
            </div>
          ))}
        </dl>
      )}
      {stats?.toUtc && (
        <p className="note tabular" style={{ margin: 0 }}>
          Window through {new Date(stats.toUtc).toLocaleTimeString()}
          {simulated ? ' · Simulated demo statistics' : ''}
        </p>
      )}
    </section>
  );
}
