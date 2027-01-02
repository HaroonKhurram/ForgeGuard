import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { MACHINE_IDS, normalizeStatus } from './status.js';

const KNOWN_MACHINES = new Set(MACHINE_IDS);
const MAX_ALERTS = 20;

function normalizeDeviceId(deviceId) {
  if (typeof deviceId !== 'string') return null;
  const id = deviceId.trim().toLowerCase();
  return KNOWN_MACHINES.has(id) ? id : null;
}

/**
 * Applies a SignalR TelemetryReceived payload ({ device_id, time, vibration, temp })
 * to the machines state map. Restores SensorOffline machines back to Normal on arrival.
 */
export function applyTelemetryEvent(machines, event) {
  if (!event || typeof event !== 'object') return machines;
  const id = normalizeDeviceId(event.device_id);
  if (!id) return machines;

  const prev = machines[id] ?? { status: 'Normal' };
  const nextStatus = prev.status === 'SensorOffline' ? 'Normal' : normalizeStatus(prev.status);
  const vibration = typeof event.vibration === 'number' && Number.isFinite(event.vibration)
    ? event.vibration
    : prev.vibration;
  const temperature = typeof event.temp === 'number' && Number.isFinite(event.temp)
    ? event.temp
    : prev.temperature;

  return {
    ...machines,
    [id]: {
      ...prev,
      status: nextStatus,
      vibration,
      temperature,
      lastSeen: event.time ?? prev.lastSeen,
    },
  };
}

/**
 * Applies a SignalR MachineStatusChanged payload
 * ({ device_id, status, anomaly_score, ml_service_online, updated_at }).
 */
export function applyMachineStatusEvent(machines, event) {
  if (!event || typeof event !== 'object') return machines;
  const id = normalizeDeviceId(event.device_id);
  if (!id) return machines;

  const prev = machines[id] ?? {};
  return {
    ...machines,
    [id]: {
      ...prev,
      status: normalizeStatus(event.status),
      anomalyScore: typeof event.anomaly_score === 'number' ? event.anomaly_score : prev.anomalyScore,
      mlServiceOnline: typeof event.ml_service_online === 'boolean' ? event.ml_service_online : prev.mlServiceOnline,
      updatedAt: event.updated_at ?? prev.updatedAt,
    },
  };
}

/**
 * Records an AlertRaised payload on the affected machine and prepends it to the bounded alert list.
 */
export function applyAlertEvent(state, event) {
  if (!event || typeof event !== 'object') return state;
  const id = normalizeDeviceId(event.device_id);
  if (!id) return state;

  const alert = {
    alertId: event.alert_id ?? `${id}-${Date.now()}`,
    deviceId: id,
    sensorType: event.sensor_type ?? 'unknown',
    alertType: event.alert_type ?? 'alert',
    severity: event.severity ?? 'Warning',
    message: event.message ?? '',
    createdAt: event.created_at ?? new Date().toISOString(),
  };

  const prevMachine = state.machines[id] ?? { status: 'Normal' };
  return {
    machines: {
      ...state.machines,
      [id]: {
        ...prevMachine,
        lastAlert: alert,
      },
    },
    alerts: [alert, ...state.alerts].slice(0, MAX_ALERTS),
  };
}

/**
 * Connects to the N9 SignalR TelemetryHub and wires TelemetryReceived,
 * MachineStatusChanged, and AlertRaised handlers.
 */
export function connectTelemetryHub({
  url,
  accessTokenFactory,
  onTelemetry,
  onStatus,
  onAlert,
  onConnectionChange,
}) {
  const builder = new HubConnectionBuilder();
  if (accessTokenFactory) {
    builder.withUrl(url, { accessTokenFactory });
  } else {
    builder.withUrl(url);
  }

  const connection = builder
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Warning)
    .build();

  connection.on('TelemetryReceived', (payload) => onTelemetry?.(payload));
  connection.on('MachineStatusChanged', (payload) => onStatus?.(payload));
  connection.on('AlertRaised', (payload) => onAlert?.(payload));

  connection.onreconnecting(() => onConnectionChange?.('reconnecting'));
  connection.onreconnected(() => onConnectionChange?.('connected'));
  connection.onclose(() => onConnectionChange?.('disconnected'));

  let disposed = false;
  onConnectionChange?.('connecting');

  connection.start()
    .then(() => {
      if (!disposed) onConnectionChange?.('connected');
    })
    .catch((err) => {
      if (!disposed) onConnectionChange?.('error', err?.message ?? 'Connection failed');
    });

  return () => {
    disposed = true;
    connection.stop().catch(() => {});
  };
}
