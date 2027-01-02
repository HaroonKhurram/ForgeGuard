// Status names and semantic colours (V21 Daylight Frost design system, SRS 4.7).
export const MACHINE_IDS = ['pump1', 'pump2', 'pump3'];

export const STATUS_COLORS = {
  Normal: '#10B981',
  Warning: '#F59E0B',
  Critical: '#EF4444',
  SensorOffline: '#64748B',
};

export const STATUS_THEME = {
  Normal: {
    dot: '#10B981',
    bg: '#ECFDF5',
    text: '#047857',
    border: '#A7F3D0',
    label: 'Normal',
  },
  Warning: {
    dot: '#F59E0B',
    bg: '#FFFBEB',
    text: '#B45309',
    border: '#FDE68A',
    label: 'Warning',
  },
  Critical: {
    dot: '#EF4444',
    bg: '#FEF2F2',
    text: '#B91C1C',
    border: '#FECACA',
    label: 'Critical',
  },
  SensorOffline: {
    dot: '#64748B',
    bg: '#F1F5F9',
    text: '#475569',
    border: '#CBD5E1',
    label: 'SensorOffline',
  },
};

/** Anything missing or unrecognised is shown as SensorOffline, never as healthy. */
export const normalizeStatus = (status) =>
  Object.hasOwn(STATUS_COLORS, status) ? status : 'SensorOffline';

export const isFaulty = (status) => status === 'Warning' || status === 'Critical';

export const formatReading = (value, unit = '') =>
  Number.isFinite(value) ? `${value.toFixed(2)}${unit}` : '—';

export const formatScore = (value) =>
  Number.isFinite(value) ? value.toFixed(4) : '—';
