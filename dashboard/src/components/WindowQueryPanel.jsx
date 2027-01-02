import { useEffect, useState } from 'react';
import { fetchWindowQuery } from '../lib/apiClient.js';
import { formatReading, MACHINE_IDS, normalizeStatus } from '../lib/status.js';

export default function WindowQueryPanel({
  baseUrl,
  token,
  onUnauthorized,
  selectedMachine,
  onSelectMachine,
  machines = {},
}) {
  const [internalMachine, setInternalMachine] = useState(MACHINE_IDS[0]);
  const [sensor, setSensor] = useState('vibration');
  const [minutes, setMinutes] = useState(5);
  const [result, setResult] = useState(null);
  const [roundTripMs, setRoundTripMs] = useState(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);

  const machine = selectedMachine && MACHINE_IDS.includes(selectedMachine)
    ? selectedMachine
    : internalMachine;

  const handleMachineChange = (nextId) => {
    setInternalMachine(nextId);
    onSelectMachine?.(nextId);
  };

  async function executeQuery(targetMachine, targetSensor, targetMinutes) {
    setLoading(true);
    setError('');
    const t0 = performance.now();
    try {
      const data = await fetchWindowQuery(
        baseUrl,
        token,
        {
          machine: targetMachine,
          sensor: targetSensor,
          seconds: targetMinutes * 60,
        },
        onUnauthorized,
      );
      setRoundTripMs(performance.now() - t0);
      setResult(data);
    } catch (err) {
      setResult(null);
      setRoundTripMs(null);
      setError(err.message || 'Window query failed.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    if (!token) return;
    executeQuery(machine, sensor, minutes);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [machine, sensor, minutes, baseUrl, token]);

  function handleSubmit(e) {
    e.preventDefault();
    executeQuery(machine, sensor, minutes);
  }

  const unit = sensor === 'temperature' ? ' °C' : ' m/s²';
  const isOffline = normalizeStatus(machines[machine]?.status) === 'SensorOffline';

  return (
    <div style={{ display: 'grid', gap: '18px' }} aria-label="Segment Tree window query">
      <section className="frost-card">
        <header className="card-header">
          <div className="card-title-group">
            <h2>Segment Tree Window Query (O(log n))</h2>
            <p className="card-subtitle">
              Circular-buffer range aggregation verified against linear scan
            </p>
          </div>
          {isOffline && (
            <span className="status-pill status-SensorOffline">
              <span className="status-dot" aria-hidden="true" />
              Pre-disconnect stored readings
            </span>
          )}
        </header>

        <form className="filter-bar" onSubmit={handleSubmit}>
          <label>
            <span>Machine</span>
            <select
              className="control-select"
              value={machine}
              onChange={(e) => handleMachineChange(e.target.value)}
            >
              {MACHINE_IDS.map((id) => (
                <option key={id} value={id}>{id}</option>
              ))}
            </select>
          </label>

          <label>
            <span>Sensor</span>
            <select
              className="control-select"
              value={sensor}
              onChange={(e) => setSensor(e.target.value)}
            >
              <option value="vibration">vibration</option>
              <option value="temperature">temperature</option>
            </select>
          </label>

          <label>
            <span>Window Length</span>
            <select
              className="control-select"
              value={minutes}
              onChange={(e) => setMinutes(Number(e.target.value))}
            >
              <option value={1}>Last 1 min</option>
              <option value={5}>Last 5 min</option>
              <option value={30}>Last 30 min</option>
            </select>
          </label>

          <button type="submit" className="btn-primary" disabled={loading}>
            {loading ? 'Querying…' : 'Run Query'}
          </button>
        </form>
      </section>

      {error && (
        <div className="alert-banner alert-banner-warn" role="alert">
          <span>{error}</span>
        </div>
      )}

      {result && (
        <div className="bento-bottom-grid">
          <section className="frost-card" style={{ display: 'grid', gap: '14px' }}>
            <header className="card-header" style={{ marginBottom: 0 }}>
              <div className="card-title-group">
                <h2>Aggregated Statistics · {result.machine}</h2>
                <p className="card-subtitle tabular">
                  {result.sensor} · last {minutes} min
                </p>
              </div>
            </header>

            <dl className="stats-tiles" style={{ margin: 0 }}>
              <div className="stat-tile">
                <dt>MAX</dt>
                <dd>{formatReading(result.max, unit)}</dd>
              </div>
              <div className="stat-tile">
                <dt>MIN</dt>
                <dd>{formatReading(result.min, unit)}</dd>
              </div>
              <div className="stat-tile">
                <dt>SUM</dt>
                <dd>{formatReading(result.sum, unit)}</dd>
              </div>
              <div className="stat-tile">
                <dt>AVG</dt>
                <dd>{formatReading(result.average, unit)}</dd>
              </div>
              <div className="stat-tile">
                <dt>COUNT</dt>
                <dd>{result.count}</dd>
              </div>
            </dl>
          </section>

          <section className="frost-card" style={{ display: 'grid', gap: '12px' }}>
            <header className="card-header" style={{ marginBottom: 0 }}>
              <div className="card-title-group">
                <h2>Latency Benchmark</h2>
                <p className="card-subtitle">Live backend timing &amp; verification</p>
              </div>
              {typeof result.matchesLinearScan === 'boolean' && (
                <span className={`status-pill ${result.matchesLinearScan ? 'status-Normal' : 'status-Critical'}`}>
                  <span className="status-dot" aria-hidden="true" />
                  {result.matchesLinearScan ? 'Verified' : 'Mismatch'}
                </span>
              )}
            </header>

            <div className="stats-tiles" style={{ gridTemplateColumns: '1fr 1fr' }}>
              <div className="stat-tile">
                <dt>Segment Tree</dt>
                <dd>
                  {Number.isFinite(result.segmentTreeMicroseconds)
                    ? `${result.segmentTreeMicroseconds.toFixed(1)} µs`
                    : '—'}
                </dd>
              </div>
              <div className="stat-tile">
                <dt>Linear Scan</dt>
                <dd>
                  {Number.isFinite(result.linearScanMicroseconds)
                    ? `${result.linearScanMicroseconds.toFixed(1)} µs`
                    : '—'}
                </dd>
              </div>
              <div className="stat-tile">
                <dt>HTTP Round-Trip</dt>
                <dd>{Number.isFinite(roundTripMs) ? `${roundTripMs.toFixed(1)} ms` : '—'}</dd>
              </div>
              <div className="stat-tile">
                <dt>Samples</dt>
                <dd>{result.count}</dd>
              </div>
            </div>
          </section>
        </div>
      )}
    </div>
  );
}
