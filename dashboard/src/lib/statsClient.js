// Segment Tree window statistics for one machine. Contract: docs/STATS_API.md

export const SENSORS = { vibration: '', temperature: ' °C' };
export const WINDOWS_MINUTES = [1, 5, 15, 60];

/** Checks the response shape so bad data is reported instead of displayed. */
export function parseStats(body) {
  const count = body?.count;
  if (!Number.isInteger(count) || count < 0) throw new Error('Invalid statistics response');
  if (count === 0) return { count: 0, min: null, max: null, sum: null, average: null };
  const { min, max, sum } = body;
  if (![min, max, sum].every(Number.isFinite)) throw new Error('Invalid statistics response');
  return { count, min, max, sum, average: sum / count, toUtc: body.toUtc };
}

export function createHttpStatsClient({
  baseUrl = '',
  fetchImpl = (...a) => fetch(...a),
  timeoutMs = 5000,
  getToken,
} = {}) {
  const prefix = typeof baseUrl === 'string' ? baseUrl.replace(/\/+$/, '') : '';
  return async function getStats({ machineId, sensor, minutes, signal }) {
    const query = new URLSearchParams({ sensor, minutes: String(minutes) });
    const timeout = AbortSignal.timeout(timeoutMs);
    const token = getToken?.();
    const headers = token ? { Authorization: `Bearer ${token}` } : {};
    const response = await fetchImpl(`${prefix}/api/machines/${encodeURIComponent(machineId)}/stats?${query}`, {
      headers,
      signal: signal ? AbortSignal.any([signal, timeout]) : timeout,
    });
    if (!response.ok) throw new Error(`Statistics request failed (HTTP ${response.status})`);
    return parseStats(await response.json());
  };
}

/** Simulated values, used only when explicitly in ?demo=1 mode. */
export async function mockStats({ machineId, sensor, minutes }) {
  const base = sensor === 'temperature' ? 50 : 0.8;
  const offset = 1 + Number(machineId.replace(/\D/g, '')) * 0.05;
  const count = minutes * 60;
  return parseStats({
    count,
    min: base * offset * 0.8,
    max: base * offset * 1.25,
    sum: base * offset * count,
  });
}
