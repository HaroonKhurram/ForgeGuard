import { useEffect, useState } from 'react';
import { fetchAlertHistory } from '../lib/apiClient.js';
import { MACHINE_IDS } from '../lib/status.js';

const ALERT_TYPES = [
  { value: '', label: 'All alert types' },
  { value: 'threshold', label: 'Threshold' },
  { value: 'deep anomaly', label: 'Deep Anomaly' },
  { value: 'failure risk', label: 'Failure Risk' },
  { value: 'sensor offline', label: 'Sensor Offline' },
];

function mapAlertPillClass(category = '', severity = '') {
  const cat = String(category).toLowerCase();
  const sev = String(severity).toLowerCase();
  if (cat.includes('offline')) return 'status-SensorOffline';
  if (sev === 'critical' || cat.includes('risk')) return 'status-Critical';
  if (sev === 'warning' || cat.includes('anomaly') || cat.includes('threshold')) {
    return 'status-Warning';
  }
  return 'status-Normal';
}

export function extractAnomalyKind(message = '') {
  const m = String(message).match(/\[(Point Spike|Contextual|Collective|Multivariate)\]/i);
  return m ? m[1] : null;
}

export function formatAlertCategoryLabel(category = '') {
  const raw = String(category);
  const lower = raw.toLowerCase();
  if (lower === 'threshold') return 'threshold';
  if (lower === 'deepanomaly' || lower === 'deep_anomaly' || lower === 'deep anomaly') {
    return 'deep anomaly';
  }
  if (lower === 'failurerisk' || lower === 'failure_risk' || lower === 'failure risk') {
    return 'failure risk';
  }
  if (lower === 'sensoroffline' || lower === 'sensor_offline' || lower === 'sensor offline') {
    return 'sensor offline';
  }
  return raw;
}

export default function AlertHistoryView({ baseUrl, token, onUnauthorized, fetchImpl = fetch }) {
  const [machine, setMachine] = useState('');
  const [alertType, setAlertType] = useState('');
  const [fromLocal, setFromLocal] = useState('');
  const [toLocal, setToLocal] = useState('');
  const [alerts, setAlerts] = useState(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);

  async function loadAlerts(overrides) {
    const activeMachine = overrides ? overrides.machine : machine;
    const activeType = overrides ? overrides.alertType : alertType;
    const activeFrom = overrides ? overrides.fromLocal : fromLocal;
    const activeTo = overrides ? overrides.toLocal : toLocal;

    setLoading(true);
    setError('');
    try {
      const data = await fetchAlertHistory(
        baseUrl,
        token,
        {
          machine: activeMachine || undefined,
          alertType: activeType || undefined,
          fromUtc: activeFrom ? new Date(activeFrom).toISOString() : undefined,
          toUtc: activeTo ? new Date(activeTo).toISOString() : undefined,
        },
        onUnauthorized,
        fetchImpl,
      );
      setAlerts(data ?? []);
    } catch (err) {
      setAlerts(null);
      setError(err.message || 'Alert database is currently unavailable.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    loadAlerts();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  function handleReset() {
    setMachine('');
    setAlertType('');
    setFromLocal('');
    setToLocal('');
    loadAlerts({ machine: '', alertType: '', fromLocal: '', toLocal: '' });
  }

  return (
    <div style={{ display: 'grid', gap: '18px' }} aria-label="Alert history">
      <section className="frost-card">
        <header className="card-header">
          <div className="card-title-group">
            <h2>Filter Persistent Alerts</h2>
            <p className="card-subtitle">
              Query SQLite alert history across threshold, deep anomaly, failure risk, and sensor offline events
            </p>
          </div>
        </header>

        <form
          className="filter-bar"
          onSubmit={(e) => {
            e.preventDefault();
            loadAlerts();
          }}
        >
          <label>
            <span>Machine</span>
            <select
              className="control-select"
              value={machine}
              onChange={(e) => setMachine(e.target.value)}
            >
              <option value="">All machines</option>
              {MACHINE_IDS.map((id) => (
                <option key={id} value={id}>
                  {id}
                </option>
              ))}
            </select>
          </label>

          <label>
            <span>Alert Type</span>
            <select
              className="control-select"
              value={alertType}
              onChange={(e) => setAlertType(e.target.value)}
            >
              {ALERT_TYPES.map((t) => (
                <option key={t.value} value={t.value}>
                  {t.label}
                </option>
              ))}
            </select>
          </label>

          <label>
            <span>From</span>
            <input
              type="datetime-local"
              className="control-input tabular"
              value={fromLocal}
              onChange={(e) => setFromLocal(e.target.value)}
            />
          </label>

          <label>
            <span>To</span>
            <input
              type="datetime-local"
              className="control-input tabular"
              value={toLocal}
              onChange={(e) => setToLocal(e.target.value)}
            />
          </label>

          <button type="submit" className="btn-primary" disabled={loading}>
            {loading ? 'Loading…' : 'Apply Filters'}
          </button>

          <button type="button" className="btn-secondary" disabled={loading} onClick={handleReset}>
            Reset
          </button>
        </form>
      </section>

      <section className="frost-card">
        <header className="card-header">
          <div className="card-title-group">
            <h2>Alert Log</h2>
            <p className="card-subtitle">Ordered newest first from persistent SQLite storage</p>
          </div>
          {!error && Array.isArray(alerts) && (
            <span className="chrome-pill tabular">{alerts.length} record(s)</span>
          )}
        </header>

        {error && (
          <div className="alert-banner alert-banner-error" role="alert">
            <span>Database unavailable: {error}</span>
          </div>
        )}

        {!error && alerts !== null && alerts.length === 0 && (
          <div className="empty-calm">No alerts found</div>
        )}

        {!error && alerts && alerts.length > 0 && (
          <div className="table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Timestamp</th>
                  <th>Machine</th>
                  <th>Alert Type</th>
                  <th>Severity</th>
                  <th>Message</th>
                </tr>
              </thead>
              <tbody>
                {alerts.map((a) => {
                  const pillClass = mapAlertPillClass(a.category, a.severity);
                  return (
                    <tr key={a.alertId}>
                      <td className="tabular" style={{ whiteSpace: 'nowrap' }}>
                        {new Date(a.createdAtUtc).toLocaleString()}
                      </td>
                      <td>
                        <strong className="kpi-pump-id">{a.machineId}</strong>
                      </td>
                      <td>
                        <span className={`status-pill ${pillClass}`}>
                          <span className="status-dot" aria-hidden="true" />
                          {formatAlertCategoryLabel(a.category)}
                        </span>
                        {extractAnomalyKind(a.message) && (
                          <span className="role-badge" style={{ marginLeft: '6px' }}>
                            {extractAnomalyKind(a.message)}
                          </span>
                        )}
                      </td>
                      <td>{a.severity}</td>
                      <td>{a.message}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
