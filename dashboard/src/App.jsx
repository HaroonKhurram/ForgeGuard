import { useCallback, useEffect, useMemo, useState } from 'react';
import AdminPanel from './components/AdminPanel.jsx';
import AlertHistoryView, { formatAlertCategoryLabel } from './components/AlertHistoryView.jsx';
import DigitalTwin from './components/DigitalTwin.jsx';
import FailureRiskView from './components/FailureRiskView.jsx';
import {
  ForgeGuardMark,
  IconActivity,
  IconBell,
  IconClose,
  IconHistory,
  IconList,
  IconLogout,
  IconMenu,
  IconOverview,
  IconSearch,
  IconShield,
  IconSliders,
  IconUser,
  IconUsers,
} from './components/Icons.jsx';
import LiveAlertsView from './components/LiveAlertsView.jsx';
import LiveSeriesChart from './components/LiveSeriesChart.jsx';
import LoginView from './components/LoginView.jsx';
import PredictionLogView from './components/PredictionLogView.jsx';
import WindowQueryPanel from './components/WindowQueryPanel.jsx';
import {
  fetchAlertHistory,
  fetchControlState,
  fetchLiveAlerts,
  fetchPredictions,
  fetchSeries,
  fetchSnapshot,
  fetchWindowQuery,
  getDefaultApiBaseUrl,
  loadSavedSession,
  logoutRequest,
  saveSession,
  setPumpConnection,
  toggleMlService,
} from './lib/apiClient.js';
import { createHttpStatsClient, mockStats } from './lib/statsClient.js';
import {
  MACHINE_IDS,
  STATUS_COLORS,
  formatReading,
  formatScore,
  normalizeStatus,
} from './lib/status.js';
import {
  applyAlertEvent,
  applyMachineStatusEvent,
  applyTelemetryEvent,
  connectTelemetryHub,
} from './lib/telemetryClient.js';

const EMPTY_MACHINES = {
  pump1: { status: 'Normal' },
  pump2: { status: 'Normal' },
  pump3: { status: 'Normal' },
};

const EMPTY_SERIES = {
  pump1: [],
  pump2: [],
  pump3: [],
};

const DEMO_MACHINES = {
  pump1: { status: 'Normal', vibration: 34.5, temperature: 48.1 },
  pump2: { status: 'Warning', vibration: 52.0, temperature: 61.5 },
  pump3: { status: 'SensorOffline' },
};

const SIGNALR_LABELS = {
  connecting: 'Connecting',
  connected: 'Connected',
  reconnecting: 'Reconnecting',
  disconnected: 'Disconnected',
  error: 'Disconnected',
};

const MAX_SERIES_POINTS = 1800;

export function isDemoModeEnabled(search = globalThis.location?.search ?? '') {
  if (import.meta.env.VITE_ENABLE_DEMO === 'true') return true;
  return new URLSearchParams(search).get('demo') === '1';
}

export function formatUserBadgeLabel(user) {
  if (!user) return '';
  if (!user.role || user.name === user.role) return user.name;
  return `${user.name} · ${user.role}`;
}

export function getNavigationForRole(role) {
  if (role === 'Operator') {
    return [
      { id: 'overview', label: 'Overview', headerTitle: 'Live Dashboard', icon: 'overview' },
      { id: 'telemetry', label: 'Live Telemetry', headerTitle: 'Live Telemetry', icon: 'activity' },
      { id: 'queries', label: 'Window Queries', headerTitle: 'Window Queries', icon: 'search' },
      { id: 'alerts', label: 'Live Alerts', headerTitle: 'Live Alerts', icon: 'bell' },
    ];
  }
  if (role === 'Maintenance Engineer') {
    return [
      { id: 'overview', label: 'Overview', headerTitle: 'Live Dashboard', icon: 'overview' },
      { id: 'risk', label: 'Failure Risk', headerTitle: 'Failure Risk', icon: 'shield' },
      { id: 'trends', label: 'Telemetry Trends', headerTitle: 'Telemetry Trends', icon: 'activity' },
      { id: 'predictions', label: 'Prediction Log', headerTitle: 'Prediction Log', icon: 'list' },
      { id: 'history', label: 'Alert History', headerTitle: 'Alert History', icon: 'history' },
    ];
  }
  if (role === 'Admin') {
    return [
      { id: 'users', label: 'Manage Users', headerTitle: 'Manage Users', icon: 'users' },
      { id: 'thresholds', label: 'Configure Thresholds', headerTitle: 'Configure Thresholds', icon: 'sliders' },
    ];
  }
  return [];
}

function renderNavIcon(icon) {
  if (icon === 'activity') return <IconActivity size={17} />;
  if (icon === 'search') return <IconSearch size={17} />;
  if (icon === 'bell') return <IconBell size={17} />;
  if (icon === 'shield') return <IconShield size={17} />;
  if (icon === 'list') return <IconList size={17} />;
  if (icon === 'history') return <IconHistory size={17} />;
  if (icon === 'users') return <IconUsers size={17} />;
  if (icon === 'sliders') return <IconSliders size={17} />;
  return <IconOverview size={17} />;
}

function getGreetingPrefix() {
  const h = new Date().getHours();
  if (h < 12) return 'Good morning';
  if (h < 17) return 'Good afternoon';
  return 'Good evening';
}

function MiniSparkline({ points, color }) {
  if (!Array.isArray(points) || points.length < 2) {
    return <div className="mini-sparkline" aria-hidden="true" />;
  }
  const vals = points.slice(-24).map((p) => p.vibration).filter(Number.isFinite);
  if (vals.length < 2) return <div className="mini-sparkline" aria-hidden="true" />;
  const min = Math.min(...vals);
  const max = Math.max(...vals);
  const span = max - min || 1;
  const coords = vals
    .map((v, i) => {
      const x = (i / (vals.length - 1)) * 64 + 2;
      const y = 24 - ((v - min) / span) * 20;
      return `${x.toFixed(1)},${y.toFixed(1)}`;
    })
    .join(' ');
  return (
    <svg viewBox="0 0 68 28" className="mini-sparkline" aria-hidden="true">
      <polyline fill="none" stroke={color} strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" points={coords} />
    </svg>
  );
}

export default function App() {
  const demoOptIn = isDemoModeEnabled();
  const [baseUrl, setBaseUrl] = useState(() => getDefaultApiBaseUrl());
  const [session, setSession] = useState(() => loadSavedSession());
  const [tab, setTab] = useState(() =>
    loadSavedSession()?.user?.role === 'Admin' ? 'users' : 'overview',
  );
  const [selectedPump, setSelectedPump] = useState(null);
  const [sidebarOpen, setSidebarOpen] = useState(false);
  const [connectionState, setConnectionState] = useState('connecting');
  const [mlOnline, setMlOnline] = useState(true);
  const [lastReadingAt, setLastReadingAt] = useState(null);
  const [seriesByMachine, setSeriesByMachine] = useState(EMPTY_SERIES);
  const [predictions, setPredictions] = useState([]);
  const [predictionsError, setPredictionsError] = useState('');
  const [predictionsLoading, setPredictionsLoading] = useState(false);
  const [overviewSeconds, setOverviewSeconds] = useState(300);
  const [quickStats, setQuickStats] = useState(null);
  const [resetTwinCount, setResetTwinCount] = useState(0);
  const [controlsOpen, setControlsOpen] = useState(false);
  const [controlBusy, setControlBusy] = useState('');
  const [controlError, setControlError] = useState('');
  const [controlState, setControlState] = useState({
    mlForcedOffline: false,
    circuitState: 'Closed',
    queueDepth: 0,
  });
  const [state, setState] = useState(() => ({
    machines: demoOptIn ? DEMO_MACHINES : EMPTY_MACHINES,
    alerts: [],
  }));

  const user = session?.user ?? null;
  const token = session?.token ?? null;
  const isOperator = user?.role === 'Operator';
  const isEngineer = user?.role === 'Maintenance Engineer';
  const isStreamRole = isOperator || isEngineer;

  const navItems = useMemo(() => getNavigationForRole(user?.role), [user?.role]);
  const activeNav = navItems.find((n) => n.id === tab) ?? navItems[0];

  useEffect(() => {
    if (navItems.length > 0 && !navItems.some((n) => n.id === tab)) {
      setTab(navItems[0].id);
    }
  }, [navItems, tab]);

  const handleLogout = useCallback(() => {
    if (token) logoutRequest(baseUrl, token);
    saveSession(null);
    setSession(null);
    setSelectedPump(null);
    setPredictions([]);
    setPredictionsError('');
    setQuickStats(null);
    setSeriesByMachine(EMPTY_SERIES);
    setLastReadingAt(null);
    setSidebarOpen(false);
    setState({ machines: EMPTY_MACHINES, alerts: [] });
  }, [baseUrl, token]);

  const handleUnauthorized = useCallback(() => {
    saveSession(null);
    setSession(null);
    setSidebarOpen(false);
  }, []);

  function handleLoginSuccess(data) {
    saveSession(data);
    setSession(data);
    setSelectedPump(null);
    setTab(data.user.role === 'Admin' ? 'users' : 'overview');
  }

  const loadPredictions = useCallback(() => {
    if (!token || !isEngineer) return;
    setPredictionsLoading(true);
    fetchPredictions(baseUrl, token, undefined, handleUnauthorized)
      .then((rows) => {
        setPredictions(Array.isArray(rows) ? rows : []);
        setPredictionsError('');
      })
      .catch((err) => {
        setPredictionsError(err.message || 'Prediction database is currently unavailable.');
      })
      .finally(() => setPredictionsLoading(false));
  }, [baseUrl, token, isEngineer, handleUnauthorized]);

  // Operator-only Overview quick Segment Tree summary (never called for Maintenance Engineer).
  useEffect(() => {
    if (!token || !isOperator || activeNav?.id !== 'overview') return undefined;
    let active = true;
    const target = selectedPump && MACHINE_IDS.includes(selectedPump) ? selectedPump : 'pump1';
    const loadQuick = () => {
      fetchWindowQuery(baseUrl, token, { machine: target, sensor: 'vibration', seconds: overviewSeconds }, handleUnauthorized)
        .then((res) => {
          if (active) setQuickStats(res);
        })
        .catch(() => {});
    };
    loadQuick();
    const timer = setInterval(loadQuick, 5000);
    return () => {
      active = false;
      clearInterval(timer);
    };
  }, [baseUrl, token, isOperator, activeNav?.id, selectedPump, overviewSeconds, handleUnauthorized]);

  useEffect(() => {
    if (!token || !isStreamRole) return undefined;

    let active = true;

    fetchSnapshot(baseUrl, token, handleUnauthorized)
      .then((snap) => {
        if (!active || !snap) return;
        if (typeof snap.mlServiceOnline === 'boolean') setMlOnline(snap.mlServiceOnline);
        if (Array.isArray(snap.machines)) {
          let newestSeen = null;
          setState((prev) => {
            const next = { ...prev.machines };
            for (const m of snap.machines) {
              if (m.last_seen_utc && (!newestSeen || m.last_seen_utc > newestSeen)) {
                newestSeen = m.last_seen_utc;
              }
              next[m.device_id] = {
                ...next[m.device_id],
                status: m.status,
                vibration: m.vibration ?? next[m.device_id]?.vibration,
                temperature: m.temperature ?? next[m.device_id]?.temperature,
                anomalyScore: m.anomaly_score ?? next[m.device_id]?.anomalyScore,
                mlServiceOnline: m.ml_service_online,
              };
            }
            return { ...prev, machines: next };
          });
          if (newestSeen) setLastReadingAt(newestSeen);
        }
      })
      .catch(() => {});

    Promise.all(
      MACHINE_IDS.map(async (id) => {
        const [vib, temp] = await Promise.all([
          fetchSeries(baseUrl, token, { machine: id, sensor: 'vibration', seconds: 1800, maxPoints: 360 }, handleUnauthorized),
          fetchSeries(baseUrl, token, { machine: id, sensor: 'temperature', seconds: 1800, maxPoints: 360 }, handleUnauthorized),
        ]);
        const tempMap = new Map((temp ?? []).map((p) => [p.time, p.value]));
        const merged = (vib ?? []).map((p) => ({
          time: p.time,
          vibration: p.value,
          temperature: tempMap.get(p.time) ?? null,
        }));
        return [id, merged];
      }),
    )
      .then((entries) => {
        if (!active) return;
        setSeriesByMachine((prev) => {
          const next = { ...prev };
          for (const [id, merged] of entries) {
            if (merged.length > 0 && next[id].length === 0) {
              next[id] = merged;
            }
          }
          return next;
        });
      })
      .catch(() => {});

    if (isOperator) {
      fetchLiveAlerts(baseUrl, token, handleUnauthorized)
        .then((rows) => {
          if (!active || !Array.isArray(rows)) return;
          setState((prev) => ({
            ...prev,
            alerts: rows.map((r) => ({
              alertId: r.alertId,
              deviceId: r.machineId,
              sensorType: r.sensorType,
              alertType: r.category,
              severity: r.severity,
              message: r.message,
              createdAt: r.createdAtUtc,
            })),
          }));
        })
        .catch(() => {});

      fetchControlState(baseUrl, token, handleUnauthorized)
        .then((cs) => {
          if (active && cs) setControlState(cs);
        })
        .catch(() => {});
    }

    if (isEngineer) {
      fetchAlertHistory(baseUrl, token, {}, handleUnauthorized)
        .then((rows) => {
          if (!active || !Array.isArray(rows)) return;
          setState((prev) => ({
            ...prev,
            alerts: rows.slice(0, 12).map((r) => ({
              alertId: r.alertId,
              deviceId: r.machineId,
              alertType: r.category,
              severity: r.severity,
              message: r.message,
              createdAt: r.createdAtUtc,
            })),
          }));
        })
        .catch(() => {});

      loadPredictions();
    }

    const refreshControl = () => {
      if (!isOperator) return;
      fetchControlState(baseUrl, token, handleUnauthorized)
        .then((cs) => {
          if (active && cs) setControlState(cs);
        })
        .catch(() => {});
    };

    const hubUrl = `${baseUrl}/hubs/telemetry`;
    const disconnect = connectTelemetryHub({
      url: hubUrl,
      accessTokenFactory: () => token,
      onTelemetry: (payload) => {
        const stamp = payload?.time ?? new Date().toISOString();
        setLastReadingAt(stamp);
        setState((prev) => ({ ...prev, machines: applyTelemetryEvent(prev.machines, payload) }));
        const id = typeof payload?.device_id === 'string' ? payload.device_id.trim().toLowerCase() : null;
        if (id && MACHINE_IDS.includes(id)) {
          setSeriesByMachine((prev) => {
            const list = prev[id] ?? [];
            const point = {
              time: stamp,
              vibration: payload.vibration,
              temperature: payload.temp,
            };
            return {
              ...prev,
              [id]: [...list, point].slice(-MAX_SERIES_POINTS),
            };
          });
        }
      },
      onStatus: (payload) => {
        if (typeof payload?.ml_service_online === 'boolean') setMlOnline(payload.ml_service_online);
        setState((prev) => ({ ...prev, machines: applyMachineStatusEvent(prev.machines, payload) }));
        refreshControl();
        if (isEngineer && typeof payload?.anomaly_score === 'number') {
          loadPredictions();
        }
      },
      onAlert: (payload) => {
        setState((prev) => applyAlertEvent(prev, payload));
        if (isEngineer) loadPredictions();
      },
      onConnectionChange: (nextState) => setConnectionState(nextState),
    });

    return () => {
      active = false;
      disconnect();
    };
  }, [baseUrl, token, isStreamRole, isOperator, isEngineer, handleUnauthorized, loadPredictions]);

  const getStats = useMemo(() => {
    if (demoOptIn && !token) return mockStats;
    return createHttpStatsClient({ baseUrl, getToken: () => token });
  }, [demoOptIn, baseUrl, token]);

  const updateDemoMachine = (id, change) =>
    setState((prev) => ({
      ...prev,
      machines: { ...prev.machines, [id]: { ...prev.machines[id], ...change } },
    }));

  async function handlePumpToggle(machineId, action) {
    setControlBusy(machineId);
    setControlError('');
    try {
      await setPumpConnection(baseUrl, token, machineId, action, handleUnauthorized);
    } catch (err) {
      setControlError(err.message || `Could not ${action} ${machineId}.`);
    } finally {
      setControlBusy('');
    }
  }

  async function handleMlToggle() {
    setControlBusy('ml');
    setControlError('');
    const nextEnabled = controlState.mlForcedOffline || !mlOnline;
    try {
      const res = await toggleMlService(baseUrl, token, nextEnabled, handleUnauthorized);
      if (res) {
        setControlState(res);
        setMlOnline(Boolean(res.mlServiceOnline));
      }
    } catch (err) {
      setControlError(err.message || 'Could not toggle ML service.');
    } finally {
      setControlBusy('');
    }
  }

  // Explicit opt-in ?demo=1 preview when unauthenticated
  if (!user && demoOptIn) {
    return (
      <div className="floating-app-shell">
        <div className="floating-main-stack">
          <header className="floating-topbar">
            <div className="topbar-left">
              <ForgeGuardMark size={28} />
              <strong>ForgeGuard · Opt-In Demo Sandbox</strong>
            </div>
            <div className="topbar-right">
              <span className="glass-pill">
                <span className="dot-warn" aria-hidden="true" />
                Simulated Data (?demo=1)
              </span>
            </div>
          </header>

          <main className="floating-canvas">
            <details className="demo-drawer" open>
              <summary style={{ cursor: 'pointer', fontWeight: 600 }}>
                Simulated Pump Controls (Opt-In Demo Mode)
              </summary>
              <div className="demo-controls-grid">
                {MACHINE_IDS.map((id) => (
                  <label key={id}>
                    <strong>{id}</strong>
                    <select
                      className="control-select"
                      value={state.machines[id].status}
                      onChange={(e) => updateDemoMachine(id, { status: e.target.value })}
                    >
                      {Object.keys(STATUS_COLORS).map((s) => (
                        <option key={s} value={s}>
                          {s}
                        </option>
                      ))}
                    </select>
                    <input
                      type="range"
                      min="0"
                      max="70"
                      step="0.5"
                      aria-label={`${id} vibration in m/s²`}
                      value={state.machines[id].vibration ?? 0}
                      onChange={(e) => updateDemoMachine(id, { vibration: Number(e.target.value) })}
                    />
                    <span className="tabular">{state.machines[id].vibration ?? 0} m/s²</span>
                  </label>
                ))}
              </div>
            </details>

            <DigitalTwin
              machines={state.machines}
              getStats={mockStats}
              simulated
              selectedId={selectedPump}
              onSelect={setSelectedPump}
              externalResetCount={resetTwinCount}
            />
          </main>
        </div>
      </div>
    );
  }

  // Strict FR-01: Unauthenticated visitors see ONLY the Split-Panel Sign-In card.
  if (!user) {
    return (
      <LoginView
        baseUrl={baseUrl}
        onBaseUrlChange={setBaseUrl}
        showDevOverride={demoOptIn}
        onLoginSuccess={handleLoginSuccess}
      />
    );
  }

  const isStaleConnection =
    isStreamRole &&
    (connectionState === 'disconnected' ||
      connectionState === 'error' ||
      connectionState === 'reconnecting');

  const signalrDotClass =
    connectionState === 'connected'
      ? 'dot-online'
      : connectionState === 'connecting' || connectionState === 'reconnecting'
        ? 'dot-warn'
        : 'dot-offline';

  const signalrText = SIGNALR_LABELS[connectionState] ?? connectionState;

  const attentionList = [...MACHINE_IDS].sort((a, b) => {
    const rank = (s) => (s === 'Critical' ? 3 : s === 'Warning' ? 2 : s === 'SensorOffline' ? 1 : 0);
    const ra = rank(normalizeStatus(state.machines[a]?.status));
    const rb = rank(normalizeStatus(state.machines[b]?.status));
    if (rb !== ra) return rb - ra;
    return (state.machines[b]?.anomalyScore ?? 0) - (state.machines[a]?.anomalyScore ?? 0);
  });

  return (
    <div className="floating-app-shell">
      <div
        className={`sidebar-backdrop ${sidebarOpen ? 'is-open' : ''}`}
        onClick={() => setSidebarOpen(false)}
        aria-hidden="true"
      />

      {/* Floating Left Glass Sidebar */}
      <aside className={`floating-sidebar ${sidebarOpen ? 'is-open' : ''}`} aria-label="Workspace sidebar">
        <div className="sidebar-top">
          <div className="sidebar-brand">
            <div className="brand-glow-badge" style={{ width: 38, height: 38, borderRadius: 11 }}>
              <ForgeGuardMark size={26} />
            </div>
            <div>
              <div className="sidebar-brand-title">ForgeGuard</div>
              <div className="sidebar-brand-sub">Industrial IoT Platform</div>
            </div>
          </div>
          <button
            type="button"
            className="btn-icon sidebar-close-btn"
            aria-label="Close navigation drawer"
            onClick={() => setSidebarOpen(false)}
          >
            <IconClose size={17} />
          </button>
        </div>

        <nav className="sidebar-nav-section" aria-label="Role navigation">
          <span className="sidebar-section-label">Workspace</span>
          {navItems.map((item) => (
            <button
              key={item.id}
              type="button"
              className="sidebar-nav-btn"
              aria-current={activeNav?.id === item.id ? 'page' : undefined}
              onClick={() => {
                setTab(item.id);
                setSidebarOpen(false);
              }}
            >
              {renderNavIcon(item.icon)}
              <span>{item.label}</span>
              {item.id === 'alerts' && state.alerts.length > 0 && (
                <span className="nav-count-badge">{state.alerts.length}</span>
              )}
            </button>
          ))}
        </nav>

        <div className="sidebar-footer">
          {isStreamRole ? (
            <div className="sidebar-status-card" aria-label="Connection status">
              <span className="sidebar-status-title">Connection Status</span>
              <div className="sidebar-status-row">
                <span>SignalR</span>
                <span className="conn-dot-inline">
                  <span className={signalrDotClass} aria-hidden="true" />
                  {signalrText}
                </span>
              </div>
              <div className="sidebar-status-row">
                <span>ML Service</span>
                <span className="conn-dot-inline">
                  <span className={mlOnline ? 'dot-online' : 'dot-offline'} aria-hidden="true" />
                  {mlOnline ? 'Online' : 'Offline'}
                </span>
              </div>
            </div>
          ) : (
            <div className="sidebar-status-card">
              <span className="sidebar-status-title">Account Scope</span>
              <div style={{ fontSize: '0.78rem', color: '#CBD5E1' }}>
                System Administration · Users &amp; Thresholds
              </div>
            </div>
          )}
        </div>
      </aside>

      {/* Right Floating Stack */}
      <div className="floating-main-stack">
        <header className="floating-topbar">
          <div className="topbar-left">
            <button
              type="button"
              className="btn-icon mobile-menu-btn"
              aria-label="Open navigation menu"
              onClick={() => setSidebarOpen(true)}
            >
              <IconMenu size={18} />
            </button>

            {isOperator && (
              <button
                type="button"
                className="glass-pill-btn"
                aria-pressed={controlsOpen}
                onClick={() => setControlsOpen((prev) => !prev)}
              >
                <IconSliders size={14} />
                <span>Plant Controls</span>
              </button>
            )}

            {isStreamRole && (
              <>
                <span className="glass-pill" role="status">
                  <span className={signalrDotClass} aria-hidden="true" />
                  SignalR: {signalrText}
                </span>
                <span className="glass-pill">
                  <span className={mlOnline ? 'dot-online' : 'dot-offline'} aria-hidden="true" />
                  ML Service: {mlOnline ? 'Online' : 'Offline'}
                </span>
              </>
            )}
          </div>

          <div className="topbar-right">
            <span className="glass-pill">
              <IconUser size={14} />
              <span>{formatUserBadgeLabel(user)}</span>
            </span>

            <button type="button" className="glass-pill-btn" onClick={handleLogout}>
              <IconLogout size={14} />
              <span>Logout</span>
            </button>
          </div>
        </header>

        <main className={`floating-canvas ${isStaleConnection ? 'is-stale' : ''}`}>
          {isStaleConnection && (
            <div
              className={`alert-banner ${
                connectionState === 'reconnecting' ? 'alert-banner-warn' : 'alert-banner-error'
              }`}
              role="alert"
            >
              <span>
                Backend disconnected — displayed values are stale and not live ({signalrText}).
              </span>
            </div>
          )}

          {isOperator && controlsOpen && (
            <section className="frost-card" aria-label="Plant and ML drill controls">
              <div className="card-header" style={{ marginBottom: 10 }}>
                <div className="card-title-group">
                  <h2>Plant &amp; Fault Controls</h2>
                  <p className="card-subtitle">
                    Trigger real MQTT Last Will (LWT) pump disconnects/reconnects and test ML Service Circuit Breaker fallback
                  </p>
                </div>
                <button type="button" className="btn-secondary" onClick={() => setControlsOpen(false)}>
                  Hide
                </button>
              </div>

              {controlError && (
                <div className="alert-banner alert-banner-error" role="alert" style={{ marginBottom: 10 }}>
                  <span>{controlError}</span>
                </div>
              )}

              <div className="controls-drawer-grid">
                {MACHINE_IDS.map((id) => {
                  const status = normalizeStatus(state.machines[id]?.status);
                  const offline = status === 'SensorOffline';
                  return (
                    <div key={id} className="control-tile">
                      <div className="kpi-pump-top">
                        <strong className="kpi-pump-id">{id}</strong>
                        <span className={`status-pill status-${status}`}>
                          <span className="status-dot" aria-hidden="true" />
                          {status}
                        </span>
                      </div>
                      <button
                        type="button"
                        className={offline ? 'btn-primary' : 'btn-danger-outline'}
                        disabled={controlBusy === id}
                        onClick={() => handlePumpToggle(id, offline ? 'reconnect' : 'disconnect')}
                      >
                        {controlBusy === id
                          ? 'Applying…'
                          : offline
                            ? `Reconnect ${id}`
                            : `Disconnect ${id} (LWT)`}
                      </button>
                    </div>
                  );
                })}

                <div className="control-tile">
                  <div className="kpi-pump-top">
                    <strong className="kpi-pump-id">ML Service</strong>
                    <span className={`status-pill ${mlOnline ? 'status-Normal' : 'status-Critical'}`}>
                      <span className="status-dot" aria-hidden="true" />
                      {mlOnline ? 'Online' : 'Offline'}
                    </span>
                  </div>
                  <span className="note tabular">
                    Circuit: {controlState.circuitState} · Queued: {controlState.queueDepth}
                  </span>
                  <button
                    type="button"
                    className={controlState.mlForcedOffline || !mlOnline ? 'btn-primary' : 'btn-danger-outline'}
                    disabled={controlBusy === 'ml'}
                    onClick={handleMlToggle}
                  >
                    {controlBusy === 'ml'
                      ? 'Updating…'
                      : controlState.mlForcedOffline || !mlOnline
                        ? 'Turn ML Service On'
                        : 'Turn ML Service Off'}
                  </button>
                </div>
              </div>
            </section>
          )}

          {demoOptIn && isStreamRole && (
            <details className="demo-drawer">
              <summary style={{ cursor: 'pointer', fontWeight: 600 }}>
                Developer Demo Controls (?demo=1)
              </summary>
              <div className="demo-controls-grid">
                {MACHINE_IDS.map((id) => (
                  <label key={id}>
                    <strong>{id}</strong>
                    <select
                      className="control-select"
                      value={normalizeStatus(state.machines[id]?.status)}
                      onChange={(e) => updateDemoMachine(id, { status: e.target.value })}
                    >
                      {Object.keys(STATUS_COLORS).map((s) => (
                        <option key={s} value={s}>
                          {s}
                        </option>
                      ))}
                    </select>
                  </label>
                ))}
              </div>
            </details>
          )}

          {/* Canvas Header on every non-overview tab */}
          {activeNav?.id !== 'overview' && (
            <div className="canvas-hero-header">
              <div>
                <div className="canvas-kicker">{user.role} Workspace</div>
                <h1 className="canvas-title">{activeNav?.headerTitle ?? 'ForgeGuard'}</h1>
              </div>
            </div>
          )}

          {/* ---------------- Overview Tab (Operator & Maintenance Engineer) ---------------- */}
          {isStreamRole && activeNav?.id === 'overview' && (
            <>
              <div className="canvas-hero-header">
                <div>
                  <div className="canvas-kicker">
                    {isStaleConnection ? 'Connection Interrupted · Stale Data' : 'Live Monitoring · Stream Active'}
                  </div>
                  <h1 className="canvas-title">
                    {getGreetingPrefix()}, {user.role}
                  </h1>
                  <p className="canvas-subtitle tabular">
                    3 centrifugal pumps monitored ·{' '}
                    {lastReadingAt
                      ? `Last reading: ${new Date(lastReadingAt).toLocaleTimeString()}`
                      : 'Awaiting live stream...'}
                  </p>
                </div>

                <div className="controls-inline">
                  {isOperator && (
                    <div className="horizon-pill-bar" role="group" aria-label="Overview window horizon">
                      {[
                        { label: '1m', sec: 60 },
                        { label: '5m', sec: 300 },
                        { label: '30m', sec: 1800 },
                      ].map((opt) => (
                        <button
                          key={opt.label}
                          type="button"
                          aria-pressed={overviewSeconds === opt.sec}
                          onClick={() => setOverviewSeconds(opt.sec)}
                        >
                          {opt.label}
                        </button>
                      ))}
                    </div>
                  )}
                  <button
                    type="button"
                    className="btn-secondary"
                    onClick={() => setResetTwinCount((c) => c + 1)}
                  >
                    Reset View
                  </button>
                </div>
              </div>

              {/* Row 1: Three Equal Pump KPI Cards */}
              <section className="pump-kpi-row" aria-label="Pump telemetry KPIs">
                {MACHINE_IDS.map((id) => {
                  const m = state.machines[id] ?? {};
                  const status = normalizeStatus(m.status);
                  const isSelected = selectedPump === id;
                  const offline = status === 'SensorOffline';

                  return (
                    <button
                      key={id}
                      type="button"
                      className="kpi-pump-card"
                      aria-pressed={isSelected}
                      onClick={() => setSelectedPump((prev) => (prev === id ? null : id))}
                    >
                      <div className="kpi-pump-top">
                        <span className="kpi-pump-id">{id}</span>
                        <span className={`status-pill status-${status}`}>
                          <span className="status-dot" aria-hidden="true" />
                          {status}
                        </span>
                      </div>

                      <div className="kpi-compact-body">
                        <div style={{ display: 'grid', gap: '3px' }}>
                          <div className="kpi-primary-reading">
                            {offline || !Number.isFinite(m.vibration) ? (
                              '—'
                            ) : (
                              <>
                                {m.vibration.toFixed(2)}{' '}
                                <span className="kpi-metric-unit">m/s²</span>
                              </>
                            )}
                          </div>
                          <div className="kpi-sub-readings">
                            <span>
                              {offline ? 'LWT Disconnect' : `${formatReading(m.temperature, ' °C')}`}
                            </span>
                            <span>Score {offline ? '—' : formatScore(m.anomalyScore)}</span>
                          </div>
                        </div>

                        <MiniSparkline
                          points={offline ? [] : seriesByMachine[id]}
                          color={STATUS_COLORS[status]}
                        />
                      </div>
                    </button>
                  );
                })}
              </section>

              {/* Row 2: Wide 3D Digital Twin + Nested Dark Glass Alerts */}
              <div className="overview-hero-row">
                <DigitalTwin
                  machines={state.machines}
                  getStats={isOperator ? getStats : undefined}
                  simulated={false}
                  selectedId={selectedPump}
                  onSelect={setSelectedPump}
                  externalResetCount={resetTwinCount}
                />

                {isOperator ? (
                  <aside className="dark-glass-card" aria-label="Live alerts">
                    <div className="card-header" style={{ marginBottom: 0 }}>
                      <div className="card-title-group">
                        <div style={{ display: 'flex', alignItems: 'center', gap: '8px' }}>
                          <span className="status-pill status-Normal" style={{ padding: '2px 8px' }}>
                            <span className="status-dot" aria-hidden="true" />
                            Live
                          </span>
                          <h2>Live Alerts</h2>
                        </div>
                        <p className="card-subtitle">Recent SignalR &amp; LSTM alerts</p>
                      </div>
                      <strong className="tabular" style={{ fontSize: '1.15rem' }}>
                        {state.alerts.length} Active
                      </strong>
                    </div>

                    {state.alerts.length === 0 ? (
                      <div className="dark-alert-item">
                        <span className="dark-alert-msg">No active alerts yet</span>
                      </div>
                    ) : (
                      <div className="dark-alert-list">
                        {state.alerts.slice(0, 4).map((a) => (
                          <div key={a.alertId} className="dark-alert-item">
                            <div className="dark-alert-top">
                              <span>
                                {a.deviceId} · {formatAlertCategoryLabel(a.alertType || a.severity)}
                              </span>
                              <span className="dark-alert-time">
                                {a.createdAt ? new Date(a.createdAt).toLocaleTimeString() : 'Live'}
                              </span>
                            </div>
                            <p className="dark-alert-msg">{a.message}</p>
                          </div>
                        ))}
                      </div>
                    )}

                    <button
                      type="button"
                      className="glass-pill-btn"
                      style={{ marginTop: 'auto', justifyContent: 'center' }}
                      onClick={() => setTab('alerts')}
                    >
                      View All Live Alerts
                    </button>
                  </aside>
                ) : (
                  <aside className="dark-glass-card" aria-label="Attention queue">
                    <div className="card-header" style={{ marginBottom: 0 }}>
                      <div className="card-title-group">
                        <h2>Attention Queue</h2>
                        <p className="card-subtitle">Prioritized pump risk &amp; alerts</p>
                      </div>
                    </div>

                    <div className="dark-alert-list">
                      {attentionList.map((id) => {
                        const m = state.machines[id] ?? {};
                        const st = normalizeStatus(m.status);
                        return (
                          <div key={id} className="dark-alert-item">
                            <div className="dark-alert-top">
                              <span>{id}</span>
                              <span className={`status-pill status-${st}`}>
                                <span className="status-dot" aria-hidden="true" />
                                {st}
                              </span>
                            </div>
                            <p className="dark-alert-msg tabular">
                              Anomaly Score: {st === 'SensorOffline' ? '—' : formatScore(m.anomalyScore)}
                            </p>
                          </div>
                        );
                      })}
                    </div>

                    <div style={{ marginTop: 'auto', display: 'grid', gap: '8px' }}>
                      <button
                        type="button"
                        className="glass-pill-btn"
                        style={{ justifyContent: 'center' }}
                        onClick={() => setTab('risk')}
                      >
                        Open Failure Risk
                      </button>
                      <button
                        type="button"
                        className="glass-pill-btn"
                        style={{ justifyContent: 'center' }}
                        onClick={() => setTab('history')}
                      >
                        Open Alert History
                      </button>
                    </div>
                  </aside>
                )}
              </div>

              {/* Bottom Operator-only Segment Tree Strip */}
              {isOperator && (
                <section className="stats-tiles" aria-label="Overview Segment Tree quick stats">
                  <div className="stat-tile">
                    <dt>MAX ({quickStats?.machine ?? (selectedPump || 'pump1')})</dt>
                    <dd>{quickStats ? formatReading(quickStats.max, ' m/s²') : '—'}</dd>
                  </div>
                  <div className="stat-tile">
                    <dt>MIN</dt>
                    <dd>{quickStats ? formatReading(quickStats.min, ' m/s²') : '—'}</dd>
                  </div>
                  <div className="stat-tile">
                    <dt>AVG</dt>
                    <dd>{quickStats ? formatReading(quickStats.average, ' m/s²') : '—'}</dd>
                  </div>
                  <div className="stat-tile">
                    <dt>COUNT</dt>
                    <dd>{quickStats ? quickStats.count : '—'}</dd>
                  </div>
                  <div className="stat-tile">
                    <dt>Tree Latency · O(log n)</dt>
                    <dd>
                      {quickStats && Number.isFinite(quickStats.segmentTreeMicroseconds)
                        ? `${quickStats.segmentTreeMicroseconds.toFixed(1)} µs`
                        : '—'}
                    </dd>
                  </div>
                </section>
              )}
            </>
          )}

          {/* ---------------- Operator Dedicated Tabs ---------------- */}
          {isOperator && activeNav?.id === 'telemetry' && (
            <LiveSeriesChart
              seriesByMachine={seriesByMachine}
              machines={state.machines}
              selectedMachine={selectedPump}
              onSelectMachine={setSelectedPump}
              lastReadingAt={lastReadingAt}
            />
          )}

          {isOperator && activeNav?.id === 'queries' && (
            <WindowQueryPanel
              baseUrl={baseUrl}
              token={token}
              onUnauthorized={handleUnauthorized}
              selectedMachine={selectedPump}
              onSelectMachine={setSelectedPump}
              machines={state.machines}
            />
          )}

          {isOperator && activeNav?.id === 'alerts' && (
            <LiveAlertsView
              alerts={state.alerts}
              onInspectPump={(id) => {
                setSelectedPump(id);
                setTab('overview');
              }}
            />
          )}

          {/* ---------------- Maintenance Engineer Dedicated Tabs ---------------- */}
          {isEngineer && activeNav?.id === 'risk' && (
            <FailureRiskView
              machines={state.machines}
              predictions={predictions}
              predictionsError={predictionsError}
              selectedPump={selectedPump}
              onSelectPump={setSelectedPump}
              onRefresh={loadPredictions}
            />
          )}

          {isEngineer && activeNav?.id === 'trends' && (
            <LiveSeriesChart
              seriesByMachine={seriesByMachine}
              machines={state.machines}
              selectedMachine={selectedPump}
              onSelectMachine={setSelectedPump}
              lastReadingAt={lastReadingAt}
            />
          )}

          {isEngineer && activeNav?.id === 'predictions' && (
            <PredictionLogView
              predictions={predictions}
              error={predictionsError}
              loading={predictionsLoading}
              onRefresh={loadPredictions}
            />
          )}

          {isEngineer && activeNav?.id === 'history' && (
            <AlertHistoryView
              baseUrl={baseUrl}
              token={token}
              onUnauthorized={handleUnauthorized}
            />
          )}

          {/* ---------------- Admin Dedicated Tabs ---------------- */}
          {user.role === 'Admin' && (
            <AdminPanel
              baseUrl={baseUrl}
              token={token}
              currentUser={user}
              tab={activeNav?.id === 'thresholds' ? 'thresholds' : 'users'}
              onUnauthorized={handleUnauthorized}
            />
          )}
        </main>
      </div>
    </div>
  );
}
