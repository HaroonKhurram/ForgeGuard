import { useMemo, useState } from 'react';
import { formatScore, MACHINE_IDS } from '../lib/status.js';
import { IconDownload } from './Icons.jsx';

export function buildPredictionsCsv(rows) {
  const header = ['prediction_id', 'machine_id', 'window_end_utc', 'anomaly_score', 'is_anomaly', 'risk_level', 'model_version'];
  const lines = [header.join(',')];
  for (const r of rows) {
    lines.push([
      r.predictionId,
      r.machineId,
      r.windowEndUtc,
      r.score,
      r.isAnomaly ? 'true' : 'false',
      r.riskLevel,
      r.modelVersion ?? '',
    ].join(','));
  }
  return lines.join('\n');
}

export default function PredictionLogView({ predictions, error, loading, onRefresh }) {
  const [machine, setMachine] = useState('');
  const [riskLevel, setRiskLevel] = useState('');
  const [anomalousOnly, setAnomalousOnly] = useState(false);

  const filtered = useMemo(() => {
    return (predictions ?? []).filter((r) => {
      if (machine && r.machineId !== machine) return false;
      if (riskLevel && r.riskLevel !== riskLevel) return false;
      if (anomalousOnly && !r.isAnomaly) return false;
      return true;
    });
  }, [predictions, machine, riskLevel, anomalousOnly]);

  function handleExportCsv() {
    const csv = buildPredictionsCsv(filtered);
    const blob = new Blob([csv], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = `forgeguard-predictions-${new Date().toISOString().slice(0, 10)}.csv`;
    link.click();
    URL.revokeObjectURL(url);
  }

  return (
    <div style={{ display: 'grid', gap: '18px' }} aria-label="Prediction log">
      <section className="frost-card">
        <header className="card-header">
          <div className="card-title-group">
            <h2>Filter LSTM Predictions</h2>
            <p className="card-subtitle">
              Persisted SQLite PREDICTION rows scored by the LSTM Autoencoder
            </p>
          </div>
          <div className="controls-inline">
            {onRefresh && (
              <button type="button" className="btn-secondary" disabled={loading} onClick={onRefresh}>
                {loading ? 'Refreshing…' : 'Refresh'}
              </button>
            )}
            <button
              type="button"
              className="btn-primary"
              disabled={filtered.length === 0}
              onClick={handleExportCsv}
            >
              <IconDownload size={15} />
              <span>Export CSV</span>
            </button>
          </div>
        </header>

        <div className="filter-bar">
          <label>
            <span>Machine</span>
            <select className="control-select" value={machine} onChange={(e) => setMachine(e.target.value)}>
              <option value="">All machines</option>
              {MACHINE_IDS.map((id) => (
                <option key={id} value={id}>{id}</option>
              ))}
            </select>
          </label>

          <label>
            <span>Risk Level</span>
            <select className="control-select" value={riskLevel} onChange={(e) => setRiskLevel(e.target.value)}>
              <option value="">All risk levels</option>
              <option value="Normal">Normal</option>
              <option value="Warning">Warning</option>
              <option value="Critical">Critical</option>
            </select>
          </label>

          <label style={{ display: 'inline-flex', alignItems: 'center', gap: '8px', height: '38px' }}>
            <input
              type="checkbox"
              checked={anomalousOnly}
              onChange={(e) => setAnomalousOnly(e.target.checked)}
            />
            <span>Anomalous Only</span>
          </label>
        </div>
      </section>

      <section className="frost-card">
        <header className="card-header">
          <div className="card-title-group">
            <h2>Prediction History</h2>
            <p className="card-subtitle">Newest scored windows first</p>
          </div>
          {!error && <span className="chrome-pill tabular">{filtered.length} row(s)</span>}
        </header>

        {error && (
          <div className="alert-banner alert-banner-error" role="alert">
            <span>Database unavailable: {error}</span>
          </div>
        )}

        {!error && filtered.length === 0 && (
          <div className="empty-calm">No predictions recorded yet</div>
        )}

        {!error && filtered.length > 0 && (
          <div className="table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Timestamp</th>
                  <th>Machine</th>
                  <th>Anomaly Score</th>
                  <th>Anomalous</th>
                  <th>Risk Level</th>
                </tr>
              </thead>
              <tbody>
                {filtered.map((r) => (
                  <tr key={r.predictionId}>
                    <td className="tabular" style={{ whiteSpace: 'nowrap' }}>
                      {new Date(r.windowEndUtc).toLocaleString()}
                    </td>
                    <td><strong className="kpi-pump-id">{r.machineId}</strong></td>
                    <td className="tabular">{formatScore(r.score)}</td>
                    <td>
                      <span className={`status-pill ${r.isAnomaly ? 'status-Critical' : 'status-Normal'}`}>
                        <span className="status-dot" aria-hidden="true" />
                        {r.isAnomaly ? 'Yes' : 'No'}
                      </span>
                    </td>
                    <td>
                      <span className={`status-pill status-${r.riskLevel || 'Normal'}`}>
                        <span className="status-dot" aria-hidden="true" />
                        {r.riskLevel}
                      </span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
