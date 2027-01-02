import { useMemo, useState } from 'react';
import { formatScore, MACHINE_IDS, normalizeStatus } from '../lib/status.js';

const RISK_STEPS = ['Normal', 'Warning', 'Critical'];

export function PredictionWindowRing({ predictions }) {
  const hasRows = Array.isArray(predictions) && predictions.length > 0;
  const total = hasRows ? predictions.length : 0;
  const anomalous = hasRows ? predictions.filter((p) => Boolean(p.isAnomaly)).length : 0;
  const ratio = hasRows ? anomalous / total : 0;
  const radius = 28;
  const circumference = 2 * Math.PI * radius;
  const dash = circumference * ratio;

  return (
    <div className="risk-donut-card" aria-label="Scored LSTM windows summary">
      <svg width="72" height="72" viewBox="0 0 72 72" aria-hidden="true" style={{ flexShrink: 0 }}>
        <circle cx="36" cy="36" r={radius} fill="none" stroke="#E2E8F0" strokeWidth="7" />
        {hasRows && (
          <circle
            cx="36"
            cy="36"
            r={radius}
            fill="none"
            stroke={anomalous > 0 ? '#F59E0B' : '#10B981'}
            strokeWidth="7"
            strokeLinecap="round"
            strokeDasharray={`${dash.toFixed(2)} ${circumference.toFixed(2)}`}
            transform="rotate(-90 36 36)"
          />
        )}
        <text
          x="36"
          y="40"
          textAnchor="middle"
          fontSize="13"
          fontWeight="700"
          fill="#0F172A"
          style={{ fontVariantNumeric: 'tabular-nums' }}
        >
          {hasRows ? `${Math.round(ratio * 100)}%` : '—'}
        </text>
      </svg>
      <div style={{ display: 'grid', gap: '3px' }}>
        <span className="kpi-metric-label">Scored LSTM Windows</span>
        {hasRows ? (
          <>
            <strong className="tabular" style={{ fontSize: '1.02rem' }}>
              {anomalous} / {total} scored windows
            </strong>
            <span className="note tabular">
              {Math.round(ratio * 100)}% anomalous in recent log
            </span>
          </>
        ) : (
          <>
            <strong className="tabular" style={{ fontSize: '1.02rem' }}>—</strong>
            <span className="note">No windows scored yet</span>
          </>
        )}
      </div>
    </div>
  );
}

function AnomalyScoreChart({ rows, machine }) {
  const [hovered, setHovered] = useState(null);

  const ordered = useMemo(() => {
    const filtered = machine ? rows.filter((r) => r.machineId === machine) : rows;
    return [...filtered]
      .sort((a, b) => new Date(a.windowEndUtc).getTime() - new Date(b.windowEndUtc).getTime())
      .slice(-60);
  }, [rows, machine]);

  if (ordered.length === 0) {
    return (
      <div className="empty-calm">
        No scored LSTM windows recorded for {machine} yet
      </div>
    );
  }

  const values = ordered.map((r) => Number(r.score) || 0);
  const min = Math.min(0, ...values);
  const max = Math.max(...values, 0.5);
  const span = max - min || 1;
  const w = 640;
  const h = 160;
  const padX = 16;
  const padY = 14;

  const points = ordered.map((r, i) => {
    const x = padX + (ordered.length === 1 ? (w - 2 * padX) / 2 : (i / (ordered.length - 1)) * (w - 2 * padX));
    const y = h - padY - (((Number(r.score) || 0) - min) / span) * (h - 2 * padY);
    return { x, y, row: r };
  });

  const line = points.map((p) => `${p.x.toFixed(1)},${p.y.toFixed(1)}`).join(' ');
  const gridYs = [padY, h / 2, h - padY];

  return (
    <div className="chart-box">
      <div className="chart-head">
        <span className="chart-label">Anomaly Score Over Time · {machine}</span>
        <span className="note tabular">
          {hovered
            ? `${new Date(hovered.windowEndUtc).toLocaleTimeString()} · ${formatScore(hovered.score)} (${hovered.isAnomaly ? 'Anomalous' : 'Normal'})`
            : `${ordered.length} recent windows`}
        </span>
      </div>
      <svg viewBox={`0 0 ${w} ${h}`} className="sparkline" style={{ height: '165px' }} role="img" aria-label={`Anomaly score chart for ${machine}`}>
        {gridYs.map((gy) => (
          <line key={gy} x1={padX} y1={gy} x2={w - padX} y2={gy} stroke="#E2E8F0" strokeWidth="1" strokeDasharray="3 3" />
        ))}
        <polyline fill="none" stroke="#2563EB" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round" points={line} />
        {points.map((p) => (
          <circle
            key={p.row.predictionId}
            cx={p.x}
            cy={p.y}
            r={p.row.isAnomaly ? 4.4 : 2.6}
            fill={p.row.isAnomaly ? '#EF4444' : '#2563EB'}
            stroke="#FFFFFF"
            strokeWidth="1.2"
            style={{ cursor: 'pointer' }}
            onMouseEnter={() => setHovered(p.row)}
            onMouseLeave={() => setHovered(null)}
          />
        ))}
      </svg>
      <div className="chart-range tabular">
        <span>Min {min.toFixed(4)}</span>
        <span>Red dots = flagged anomalous by LSTM</span>
        <span>Max {max.toFixed(4)}</span>
      </div>
    </div>
  );
}

export default function FailureRiskView({
  machines,
  predictions,
  predictionsError,
  selectedPump,
  onSelectPump,
  onRefresh,
}) {
  const activeMachine = selectedPump && MACHINE_IDS.includes(selectedPump) ? selectedPump : MACHINE_IDS[0];

  return (
    <div style={{ display: 'grid', gap: '18px' }} aria-label="Failure risk">
      {predictionsError && (
        <div className="alert-banner alert-banner-error" role="alert">
          <span>Database unavailable: {predictionsError}</span>
        </div>
      )}

      <div className="risk-cards-grid">
        {MACHINE_IDS.map((id) => {
          const m = machines[id] ?? {};
          const status = normalizeStatus(m.status);
          const offline = status === 'SensorOffline';
          const latestRow = predictions.find((p) => p.machineId === id);

          return (
            <section key={id} className="frost-card" style={{ display: 'grid', gap: '12px' }}>
              <div className="kpi-pump-top">
                <strong className="kpi-pump-id">{id}</strong>
                <span className={`status-pill status-${status}`}>
                  <span className="status-dot" aria-hidden="true" />
                  {status}
                </span>
              </div>

              <div className="risk-stepper" aria-label={`${id} risk state machine`}>
                {RISK_STEPS.map((step) => {
                  const isActive = !offline && status === step;
                  return (
                    <span
                      key={step}
                      className={`risk-step ${isActive ? `is-active status-${step}` : ''}`}
                    >
                      {step}
                    </span>
                  );
                })}
              </div>

              <p className="note" style={{ margin: 0 }}>
                {offline
                  ? 'Offline via MQTT Last Will (LWT) — awaiting reconnect'
                  : 'Critical recovers via Warning before Normal'}
              </p>

              <div className="kpi-metrics-row" style={{ gridTemplateColumns: '1fr 1fr' }}>
                <div className="kpi-metric">
                  <span className="kpi-metric-label">Latest Anomaly Score</span>
                  <span className="kpi-metric-value">
                    {offline ? '—' : formatScore(m.anomalyScore ?? latestRow?.score)}
                  </span>
                </div>
                <div className="kpi-metric">
                  <span className="kpi-metric-label">Last Scored</span>
                  <span className="note tabular" style={{ fontWeight: 600, color: 'var(--text-primary)' }}>
                    {latestRow?.windowEndUtc
                      ? new Date(latestRow.windowEndUtc).toLocaleTimeString()
                      : '—'}
                  </span>
                </div>
              </div>
            </section>
          );
        })}
      </div>

      <div className="bento-bottom-grid">
        <section className="frost-card" style={{ display: 'grid', gap: '14px' }}>
          <header className="card-header" style={{ marginBottom: 0 }}>
            <div className="card-title-group">
              <h2>LSTM Anomaly Score Trajectory</h2>
              <p className="card-subtitle">
                Reconstruction error per scored window from GET /api/predictions
              </p>
            </div>
            <div className="controls-inline">
              {MACHINE_IDS.map((id) => (
                <button
                  key={id}
                  type="button"
                  className="btn-icon"
                  aria-pressed={activeMachine === id}
                  onClick={() => onSelectPump?.(id)}
                >
                  {id}
                </button>
              ))}
              {onRefresh && (
                <button type="button" className="btn-secondary" onClick={onRefresh}>
                  Refresh
                </button>
              )}
            </div>
          </header>

          <AnomalyScoreChart rows={predictions} machine={activeMachine} />
        </section>

        <section className="frost-card" style={{ display: 'grid', gap: '12px' }}>
          <header className="card-header" style={{ marginBottom: 0 }}>
            <div className="card-title-group">
              <h2>Window Summary</h2>
              <p className="card-subtitle">Exact ratio across persisted predictions</p>
            </div>
          </header>
          <PredictionWindowRing predictions={predictions} />
        </section>
      </div>
    </div>
  );
}
