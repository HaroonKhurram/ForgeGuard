# Data

Do **not** commit large datasets. Put them in this folder locally; they are ignored by Git.
Commit only small sample files (a few hundred rows) in `data/sample/`.

## Sources
- **CIRA centrifugal pump dataset** (Zenodo, free): https://zenodo.org/records/18479728
  Check the dataset description for columns, units and whether it contains faults. Cite the authors in the report.
- **Our simulator** (`simulator/`): produces vibration and temperature with noise, drift and injected faults.

Write here, after inspecting the data: the columns used, units, time range, and whether faults are present.
## Simulator data (tasks I1a and I1b)

The simulator (`simulator/simulator.py`) produces **synthetic** readings for `pump1`, `pump2` and `pump3`. Its output folder is not committed.

**Calibration from CIRA (pump A, file A_2024-06-11)**
- Vibration is calibrated from `A_ACR_Pmp.SV` (m/s^2): mean 34.55, noise std 1.33.
- Temperature is calibrated from `A_Temp.PV` (degC): mean 39.05, noise std 0.028.
- The calibration window is 2024-06-11 10:50:00 to 11:21:24 UTC (running state, after warm-up).
- Idle values (vibration about 0.6 m/s^2, temperature about 24 degC), the load-cycle amplitude and all fault sizes are assumptions, not measured values.

**Units:** vibration in m/s^2, temperature in degC.

**Faults:** the CIRA recordings contain no fault labels, so they are treated as normal operation only. All faults in the simulated data are injected synthetically by the simulator and are not real machine failures.

**Injected fault types** (column `anomaly_type`): `point`, `contextual`, `collective` (gradual failure), `multivariate` and `missing`. Every injected row has `label = 1`; normal rows have `label = 0` and `anomaly_type = none`.

**Files** (written to `simulator/output/`)
| File | Content |
|---|---|
| `simulated_readings.csv` | `device_id, time, vibration, temp, label, anomaly_type, is_running, source` (`source` is `sim`) |
| `injections.csv` | one row per injected fault: `device_id, anomaly_type, start, end, n_samples, seed` |
| `simulated_messages.jsonl` | MQTT-style messages per `docs/contracts.md` (missing readings are not published) |

The same `--seed` always gives the same data and the same faults.
