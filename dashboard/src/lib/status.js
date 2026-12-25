// Status names and colours come from the work plan (section 3.2).
export const MACHINE_IDS = ['pump1', 'pump2', 'pump3'];

export const STATUS_COLORS = {
  Normal: '#22a35a',
  Warning: '#f0a11a',
  Critical: '#d93636',
  SensorOffline: '#8b929a',
};

/** Anything missing or unrecognised is shown as SensorOffline, never as healthy. */
export const normalizeStatus = (status) =>
  Object.hasOwn(STATUS_COLORS, status) ? status : 'SensorOffline';

export const isFaulty = (status) => status === 'Warning' || status === 'Critical';

export const formatReading = (value, unit = '') =>
  Number.isFinite(value) ? `${value.toFixed(2)}${unit}` : '—';
