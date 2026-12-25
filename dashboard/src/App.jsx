import { useState } from 'react';
import DigitalTwin from './components/DigitalTwin.jsx';
import { MACHINE_IDS, STATUS_COLORS } from './lib/status.js';

// Demo data. Task M4 replaces this with live SignalR events.
const initial = {
  pump1: { status: 'Normal', vibration: 0.42, temperature: 48.1 },
  pump2: { status: 'Warning', vibration: 1.37, temperature: 61.5 },
  pump3: { status: 'SensorOffline' },
};

export default function App() {
  const [machines, setMachines] = useState(initial);
  const setStatus = (id, status) => setMachines((m) => ({ ...m, [id]: { ...m[id], status } }));

  return (
    <main>
      <h1>ForgeGuard Digital Twin</h1>
      <DigitalTwin machines={machines} />
      <fieldset className="demo">
        <legend>Demo status controls (simulated data)</legend>
        {MACHINE_IDS.map((id) => (
          <label key={id}>
            {id}
            <select value={machines[id].status} onChange={(e) => setStatus(id, e.target.value)}>
              {Object.keys(STATUS_COLORS).map((s) => (
                <option key={s}>{s}</option>
              ))}
            </select>
          </label>
        ))}
      </fieldset>
    </main>
  );
}
