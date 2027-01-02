const SESSION_KEY = 'forgeguard_auth';

export function getDefaultApiBaseUrl() {
  if (import.meta.env.VITE_API_BASE_URL) {
    return import.meta.env.VITE_API_BASE_URL.replace(/\/+$/, '');
  }
  if (import.meta.env.VITE_API_TARGET) {
    return '';
  }
  return 'http://127.0.0.1:5050';
}

export function loadSavedSession() {
  try {
    const raw = globalThis.sessionStorage?.getItem(SESSION_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw);
    if (!parsed?.token || !parsed?.user?.role) return null;
    return parsed;
  } catch {
    return null;
  }
}

export function saveSession(session) {
  try {
    if (!session) globalThis.sessionStorage?.removeItem(SESSION_KEY);
    else globalThis.sessionStorage?.setItem(SESSION_KEY, JSON.stringify(session));
  } catch {
    // Ignore storage errors in restricted contexts.
  }
}

async function apiFetch(baseUrl, path, { token, method = 'GET', body, onUnauthorized, fetchImpl = fetch } = {}) {
  const headers = {};
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body !== undefined) headers['Content-Type'] = 'application/json';

  const res = await fetchImpl(`${baseUrl}${path}`, {
    method,
    headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });

  if (res.status === 401) {
    onUnauthorized?.();
  }

  if (res.status === 204) return null;

  const text = await res.text();
  let json = null;
  try {
    json = text ? JSON.parse(text) : null;
  } catch {
    json = null;
  }

  if (!res.ok) {
    const err = new Error(json?.error || `Request failed (HTTP ${res.status})`);
    err.status = res.status;
    throw err;
  }
  return json;
}

export function loginRequest(baseUrl, email, password, fetchImpl = fetch) {
  return apiFetch(baseUrl, '/api/auth/login', {
    method: 'POST',
    body: { email, password },
    fetchImpl,
  });
}

export function logoutRequest(baseUrl, token, fetchImpl = fetch) {
  return apiFetch(baseUrl, '/api/auth/logout', { method: 'POST', token, fetchImpl }).catch(() => null);
}

export function fetchSnapshot(baseUrl, token, onUnauthorized) {
  return apiFetch(baseUrl, '/api/dashboard/snapshot', { token, onUnauthorized });
}

export function fetchSeries(baseUrl, token, { machine, sensor, seconds = 300, maxPoints = 180 }, onUnauthorized) {
  const q = new URLSearchParams({ machine, sensor, seconds: String(seconds), maxPoints: String(maxPoints) });
  return apiFetch(baseUrl, `/api/series?${q}`, { token, onUnauthorized });
}

export function fetchWindowQuery(baseUrl, token, { machine, sensor, seconds }, onUnauthorized) {
  const q = new URLSearchParams({ machine, sensor, seconds: String(seconds) });
  return apiFetch(baseUrl, `/api/query/window?${q}`, { token, onUnauthorized });
}

export function fetchLiveAlerts(baseUrl, token, onUnauthorized) {
  return apiFetch(baseUrl, '/api/alerts/live', { token, onUnauthorized });
}

export function fetchAlertHistory(baseUrl, token, { machine, alertType, fromUtc, toUtc } = {}, onUnauthorized, fetchImpl = fetch) {
  const q = new URLSearchParams();
  if (machine) q.set('machine', machine);
  if (alertType) q.set('alertType', alertType);
  if (fromUtc) q.set('fromUtc', fromUtc);
  if (toUtc) q.set('toUtc', toUtc);
  const qs = q.toString();
  return apiFetch(baseUrl, `/api/alerts${qs ? `?${qs}` : ''}`, { token, onUnauthorized, fetchImpl });
}

export function fetchPredictions(baseUrl, token, machine, onUnauthorized) {
  const q = new URLSearchParams();
  if (machine) q.set('machine', machine);
  const qs = q.toString();
  return apiFetch(baseUrl, `/api/predictions${qs ? `?${qs}` : ''}`, { token, onUnauthorized });
}

export function fetchUsers(baseUrl, token, onUnauthorized) {
  return apiFetch(baseUrl, '/api/users', { token, onUnauthorized });
}

export function createUser(baseUrl, token, payload, onUnauthorized) {
  return apiFetch(baseUrl, '/api/users', { method: 'POST', token, body: payload, onUnauthorized });
}

export function updateUser(baseUrl, token, userId, payload, onUnauthorized) {
  return apiFetch(baseUrl, `/api/users/${userId}`, { method: 'PUT', token, body: payload, onUnauthorized });
}

export function deleteUser(baseUrl, token, userId, onUnauthorized) {
  return apiFetch(baseUrl, `/api/users/${userId}`, { method: 'DELETE', token, onUnauthorized });
}

export function fetchThresholds(baseUrl, token, onUnauthorized) {
  return apiFetch(baseUrl, '/api/thresholds', { token, onUnauthorized });
}

export function upsertThreshold(baseUrl, token, sensorId, payload, onUnauthorized) {
  return apiFetch(baseUrl, `/api/thresholds/${sensorId}`, { method: 'PUT', token, body: payload, onUnauthorized });
}

export function deleteThreshold(baseUrl, token, sensorId, onUnauthorized) {
  return apiFetch(baseUrl, `/api/thresholds/${sensorId}`, { method: 'DELETE', token, onUnauthorized });
}

export function fetchControlState(baseUrl, token, onUnauthorized) {
  return apiFetch(baseUrl, '/api/control/state', { token, onUnauthorized });
}

export function toggleMlService(baseUrl, token, enabled, onUnauthorized) {
  return apiFetch(baseUrl, '/api/control/ml', {
    method: 'POST',
    token,
    body: { enabled },
    onUnauthorized,
  });
}

export function setPumpConnection(baseUrl, token, machineId, action, onUnauthorized) {
  return apiFetch(baseUrl, `/api/control/pumps/${machineId}/${action}`, {
    method: 'POST',
    token,
    onUnauthorized,
  });
}
