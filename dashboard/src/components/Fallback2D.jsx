import { MACHINE_IDS, STATUS_COLORS, formatReading, normalizeStatus } from '../lib/status.js';

export default function Fallback2D({ machines, reason }) {
  return (
    <div className="fallback">
      <p role="status">{reason} Showing the 2D view.</p>
      <div className="cards">
        {MACHINE_IDS.map((id) => {
          const data = machines[id] ?? {};
          const status = normalizeStatus(data.status);
          return (
            <div key={id} className="card" style={{ borderTopColor: STATUS_COLORS[status] }}>
              <strong>{id}</strong>
              <span>{status}</span>
              <span>Vibration: {formatReading(data.vibration)}</span>
              <span>Temperature: {formatReading(data.temperature, ' °C')}</span>
            </div>
          );
        })}
      </div>
    </div>
  );
}
