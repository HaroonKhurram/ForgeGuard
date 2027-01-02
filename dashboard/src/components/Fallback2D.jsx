import { MACHINE_IDS, formatReading, formatScore, normalizeStatus } from '../lib/status.js';

export default function Fallback2D({ machines, reason, selectedId = null, onSelect }) {
  return (
    <div className="fallback">
      <p className="fallback-notice" role="status">
        {reason} Showing the 2D schematic fallback.
      </p>
      <div className="fallback-grid">
        {MACHINE_IDS.map((id) => {
          const data = machines[id] ?? {};
          const status = normalizeStatus(data.status);
          const isSelected = selectedId === id;
          return (
            <button
              key={id}
              type="button"
              className="fallback-card"
              aria-pressed={isSelected}
              onClick={() => onSelect?.(isSelected ? null : id)}
            >
              <div className="kpi-pump-top">
                <strong className="kpi-pump-id">{id}</strong>
                <span className={`status-pill status-${status}`}>
                  <span className="status-dot" aria-hidden="true" />
                  {status}
                </span>
              </div>
              <div className="tabular note">
                Vibration: <strong>{formatReading(data.vibration, ' m/s²')}</strong>
              </div>
              <div className="tabular note">
                Temperature: <strong>{formatReading(data.temperature, ' °C')}</strong>
              </div>
              <div className="tabular note">
                Anomaly Score: <strong>{status === 'SensorOffline' ? '—' : formatScore(data.anomalyScore)}</strong>
              </div>
            </button>
          );
        })}
      </div>
    </div>
  );
}
