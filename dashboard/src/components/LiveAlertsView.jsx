import { formatAlertCategoryLabel } from './AlertHistoryView.jsx';

function mapAlertBadgeStatus(alert) {
  const cat = String(alert.alertType ?? alert.category ?? '').toLowerCase();
  const sev = String(alert.severity ?? '').toLowerCase();
  if (cat.includes('offline')) return 'SensorOffline';
  if (sev === 'critical' || cat.includes('risk')) return 'Critical';
  if (sev === 'warning' || cat.includes('anomaly') || cat.includes('threshold')) return 'Warning';
  return 'Normal';
}

function extractAnomalyKind(message = '') {
  const m = String(message).match(/\[(Point Spike|Contextual|Collective|Multivariate)\]/i);
  return m ? m[1] : null;
}

export default function LiveAlertsView({ alerts, onInspectPump }) {
  return (
    <section className="frost-card" aria-label="Live alerts">
      <header className="card-header">
        <div className="card-title-group">
          <h2>Live Alerts Stream</h2>
          <p className="card-subtitle">
            Real-time SignalR alerts &amp; in-memory AlertHistory (newest first)
          </p>
        </div>
        <span className="chrome-pill tabular">{alerts.length} active</span>
      </header>

      {alerts.length === 0 ? (
        <div className="empty-calm">No active alerts yet</div>
      ) : (
        <ul className="alerts-feed-list">
          {alerts.map((a) => {
            const badgeStatus = mapAlertBadgeStatus(a);
            return (
              <li key={a.alertId} className="alert-feed-item alert-feed-row">
                <div className="alert-feed-main">
                  <div className="alert-feed-top">
                    <div style={{ display: 'flex', alignItems: 'center', gap: '8px' }}>
                      <strong className="alert-feed-pump">{a.deviceId}</strong>
                      <span className={`status-pill status-${badgeStatus}`}>
                        <span className="status-dot" aria-hidden="true" />
                        {formatAlertCategoryLabel(a.alertType || a.severity)}
                      </span>
                      {extractAnomalyKind(a.message) && (
                        <span className="role-badge">{extractAnomalyKind(a.message)}</span>
                      )}
                      <span className="note">{a.severity}</span>
                    </div>
                    <span className="alert-feed-time">
                      {a.createdAt ? new Date(a.createdAt).toLocaleString() : 'Live'}
                    </span>
                  </div>
                  <p className="alert-feed-msg">{a.message}</p>
                </div>
                <button
                  type="button"
                  className="btn-secondary"
                  style={{ flexShrink: 0 }}
                  onClick={() => onInspectPump?.(a.deviceId)}
                >
                  Inspect in Overview
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
