import { useId, useState } from 'react';
import { MACHINE_IDS, normalizeStatus } from '../lib/status.js';

const PUMP_COLORS = {
  pump1: '#2563EB',
  pump2: '#10B981',
  pump3: '#F59E0B',
};

function SinglePumpChart({ points, strokeColor, fillStart, label, unit }) {
  const gradId = useId();
  const [hoverIdx, setHoverIdx] = useState(null);

  if (!points || points.length === 0) {
    return (
      <div className="chart-box">
        <div className="chart-head">
          <span className="chart-label">{label}</span>
          <span className="note">Awaiting live stream...</span>
        </div>
        <div className="empty-calm" style={{ padding: '22px 10px' }}>
          Awaiting live stream...
        </div>
      </div>
    );
  }

  const values = points.map((p) => p.value);
  const min = Math.min(...values);
  const max = Math.max(...values);
  const span = max - min || 1;
  const w = 640;
  const h = 160;
  const padX = 12;
  const padY = 12;

  const xy = points.map((p, i) => {
    const x = padX + (points.length === 1 ? (w - 2 * padX) / 2 : (i / (points.length - 1)) * (w - 2 * padX));
    const y = h - padY - ((p.value - min) / span) * (h - 2 * padY);
    return { x, y, point: p };
  });

  const linePoints = xy.map((p) => `${p.x.toFixed(1)},${p.y.toFixed(1)}`).join(' ');
  const baselineY = (h - padY).toFixed(1);
  const areaPath = `M ${xy[0].x.toFixed(1)},${baselineY} L ${xy.map((p) => `${p.x.toFixed(1)},${p.y.toFixed(1)}`).join(' L ')} L ${xy[xy.length - 1].x.toFixed(1)},${baselineY} Z`;
  const gridYs = [padY, h / 2, h - padY];
  const latest = values[values.length - 1];
  const hovered = hoverIdx !== null ? xy[hoverIdx] : null;

  return (
    <div className="chart-box">
      <div className="chart-head">
        <span className="chart-label">{label}</span>
        <strong className="chart-latest tabular">
          {hovered
            ? `${new Date(hovered.point.time).toLocaleTimeString()} · ${hovered.point.value.toFixed(2)}${unit}`
            : `${latest.toFixed(2)}${unit}`}
        </strong>
      </div>
      <svg
        viewBox={`0 0 ${w} ${h}`}
        className="sparkline"
        style={{ height: '160px' }}
        role="img"
        aria-label={`${label} live series`}
        onMouseLeave={() => setHoverIdx(null)}
      >
        <defs>
          <linearGradient id={gradId} x1="0" y1="0" x2="0" y2="1">
            <stop offset="0%" stopColor={fillStart} stopOpacity="0.22" />
            <stop offset="100%" stopColor={fillStart} stopOpacity="0.01" />
          </linearGradient>
        </defs>
        {gridYs.map((gy) => (
          <line key={gy} x1={padX} y1={gy} x2={w - padX} y2={gy} stroke="#E2E8F0" strokeWidth="1" strokeDasharray="3 3" />
        ))}
        {xy.length > 1 && <path d={areaPath} fill={`url(#${gradId})`} />}
        <polyline fill="none" stroke={strokeColor} strokeWidth="2.3" strokeLinecap="round" strokeLinejoin="round" points={linePoints} />
        {xy.map((p, idx) => (
          <circle
            key={`${p.point.time}-${idx}`}
            cx={p.x}
            cy={p.y}
            r={hoverIdx === idx ? 4.5 : 2}
            fill={strokeColor}
            fillOpacity={hoverIdx === idx ? 1 : 0}
            style={{ cursor: 'crosshair' }}
            onMouseEnter={() => setHoverIdx(idx)}
          />
        ))}
      </svg>
      <div className="chart-range tabular">
        <span>Min {min.toFixed(2)}{unit}</span>
        <span>{points.length} pts</span>
        <span>Max {max.toFixed(2)}{unit}</span>
      </div>
    </div>
  );
}

function AllPumpsOverlayChart({ seriesByMachine, field, label, unit }) {
  const allValues = MACHINE_IDS.flatMap((id) =>
    (seriesByMachine[id] ?? []).map((p) => p[field]).filter(Number.isFinite),
  );

  if (allValues.length === 0) {
    return (
      <div className="chart-box">
        <div className="chart-head">
          <span className="chart-label">{label} (All Pumps)</span>
          <span className="note">Awaiting live stream...</span>
        </div>
        <div className="empty-calm" style={{ padding: '22px 10px' }}>
          Awaiting live stream...
        </div>
      </div>
    );
  }

  const min = Math.min(...allValues);
  const max = Math.max(...allValues);
  const span = max - min || 1;
  const w = 640;
  const h = 160;
  const padX = 12;
  const padY = 12;
  const gridYs = [padY, h / 2, h - padY];

  return (
    <div className="chart-box">
      <div className="chart-head">
        <span className="chart-label">{label} (All Pumps Comparison)</span>
        <div className="controls-inline">
          {MACHINE_IDS.map((id) => (
            <span key={id} className="note tabular" style={{ display: 'inline-flex', alignItems: 'center', gap: '4px' }}>
              <span style={{ width: 8, height: 8, borderRadius: '50%', background: PUMP_COLORS[id] }} />
              {id}
            </span>
          ))}
        </div>
      </div>
      <svg viewBox={`0 0 ${w} ${h}`} className="sparkline" style={{ height: '160px' }} role="img" aria-label={`${label} comparison chart`}>
        {gridYs.map((gy) => (
          <line key={gy} x1={padX} y1={gy} x2={w - padX} y2={gy} stroke="#E2E8F0" strokeWidth="1" strokeDasharray="3 3" />
        ))}
        {MACHINE_IDS.map((id) => {
          const pts = (seriesByMachine[id] ?? []).filter((p) => Number.isFinite(p[field]));
          if (pts.length === 0) return null;
          const coords = pts
            .map((p, i) => {
              const x = padX + (pts.length === 1 ? (w - 2 * padX) / 2 : (i / (pts.length - 1)) * (w - 2 * padX));
              const y = h - padY - ((p[field] - min) / span) * (h - 2 * padY);
              return `${x.toFixed(1)},${y.toFixed(1)}`;
            })
            .join(' ');
          return (
            <polyline
              key={id}
              fill="none"
              stroke={PUMP_COLORS[id]}
              strokeWidth="2.1"
              strokeLinecap="round"
              strokeLinejoin="round"
              points={coords}
            />
          );
        })}
      </svg>
      <div className="chart-range tabular">
        <span>Min {min.toFixed(2)}{unit}</span>
        <span>Max {max.toFixed(2)}{unit}</span>
      </div>
    </div>
  );
}

export default function LiveSeriesChart({
  seriesByMachine = {},
  machines = {},
  selectedMachine = 'all',
  onSelectMachine,
  lastReadingAt = null,
}) {
  const [horizonSeconds, setHorizonSeconds] = useState(300);
  const mode = selectedMachine && MACHINE_IDS.includes(selectedMachine) ? selectedMachine : 'all';

  const filterByHorizon = (list) => {
    if (!Array.isArray(list) || list.length === 0) return [];
    const newest = new Date(list[list.length - 1].time).getTime();
    if (!Number.isFinite(newest)) return list;
    const cutoff = newest - horizonSeconds * 1000;
    return list.filter((p) => new Date(p.time).getTime() >= cutoff);
  };

  const trimmedByMachine = {};
  for (const id of MACHINE_IDS) {
    trimmedByMachine[id] = filterByHorizon(seriesByMachine[id] ?? []);
  }

  const singleVib = mode === 'all' ? [] : trimmedByMachine[mode].map((p) => ({ time: p.time, value: p.vibration }));
  const singleTemp = mode === 'all' ? [] : trimmedByMachine[mode].map((p) => ({ time: p.time, value: p.temperature }));

  return (
    <section className="frost-card" style={{ display: 'grid', gap: '14px' }} aria-label="Live sensor trends">
      <header className="card-header" style={{ marginBottom: 0 }}>
        <div className="card-title-group">
          <h2>Rolling Sensor Trends</h2>
          <p className="card-subtitle tabular">
            {lastReadingAt
              ? `Last reading: ${new Date(lastReadingAt).toLocaleTimeString()}`
              : 'Awaiting live stream...'}
          </p>
        </div>

        <div className="controls-inline">
          <button
            type="button"
            className="btn-icon"
            aria-pressed={mode === 'all'}
            onClick={() => onSelectMachine?.(null)}
          >
            All Pumps
          </button>
          {MACHINE_IDS.map((id) => {
            const status = normalizeStatus(machines[id]?.status);
            return (
              <button
                key={id}
                type="button"
                className="btn-icon"
                aria-pressed={mode === id}
                onClick={() => onSelectMachine?.(id)}
              >
                <span className={`status-dot`} style={{ background: status === 'SensorOffline' ? '#64748B' : '#10B981' }} />
                <span>{id}</span>
              </button>
            );
          })}
          <select
            className="control-select"
            aria-label="Time horizon"
            value={horizonSeconds}
            onChange={(e) => setHorizonSeconds(Number(e.target.value))}
          >
            <option value={60}>1 min</option>
            <option value={300}>5 min</option>
            <option value={1800}>30 min</option>
          </select>
        </div>
      </header>

      <div className="telemetry-pair-grid">
        {mode === 'all' ? (
          <>
            <AllPumpsOverlayChart seriesByMachine={trimmedByMachine} field="vibration" label="Vibration" unit=" m/s²" />
            <AllPumpsOverlayChart seriesByMachine={trimmedByMachine} field="temperature" label="Temperature" unit=" °C" />
          </>
        ) : (
          <>
            <SinglePumpChart points={singleVib} strokeColor="#2563EB" fillStart="#2563EB" label={`${mode} · Vibration`} unit=" m/s²" />
            <SinglePumpChart points={singleTemp} strokeColor="#D97706" fillStart="#F59E0B" label={`${mode} · Temperature`} unit=" °C" />
          </>
        )}
      </div>
    </section>
  );
}
