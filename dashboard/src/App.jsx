import { useState } from 'react';
import DigitalTwin from './components/DigitalTwin.jsx';
import { MACHINE_IDS, STATUS_COLORS } from './lib/status.js';

// Demo data. Task M4 replaces this with live SignalR events.
const initial = {
  pump1: { status: 'Normal', vibration: 34.5, temperature: 48.1 },
  pump2: { status: 'Warning', vibration: 52, temperature: 61.5 },
  pump3: { status: 'SensorOffline' },
};

export default function App() {
  const [machines, setMachines] = useState(initial);
  const update = (id, change) => setMachines((m) => ({ ...m, [id]: { ...m[id], ...change } }));

  return (
    <main>
      <h1>ForgeGuard Digital Twin</h1>
      <DigitalTwin machines={machines} />
      <fieldset className="demo">
        <legend>Demo controls (simulated data)</legend>
        {MACHINE_IDS.map((id) => (
          <label key={id}>
            {id}
            <select value={machines[id].status} onChange={(e) => update(id, { status: e.target.value })}>
              {Object.keys(STATUS_COLORS).map((s) => (
                <option key={s}>{s}</option>
              ))}
            </select>
            <input
              type="range"
              min="0"
              max="70"
              step="0.5"
              aria-label={`${id} vibration in m/s²`}
              value={machines[id].vibration ?? 0}
              onChange={(e) => update(id, { vibration: Number(e.target.value) })}
            />
            {machines[id].vibration ?? 0} m/s²
          </label>
        ))}
      </fieldset>
    </main>
  );
}
