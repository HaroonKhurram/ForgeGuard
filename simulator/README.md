# Simulator (Python)

I1a: normal behaviour calibrated from CIRA pump A (vibration = `A_ACR_Pmp.SV` in m/s^2, temp = `A_Temp.PV` in degC).
I1b: reproducible fault injection with ground-truth labels. MQTT publishing (N2) comes later.
Output follows `docs/contracts.md`.

## Setup / run (Windows PowerShell)
```
python -m venv venv
venv\Scripts\activate
pip install -r simulator\requirements.txt
cd simulator
python simulator.py --hours 6 --interval 1 --plot
python -m pytest -q
```
Options: `--machines`, `--hours`, `--interval`, `--start`, `--seed` (same seed = same faults), `--out`, `--no-faults`, `--plot`.

## Machine states
Each pump runs, with an idle block at minutes 50-60 of every hour (`is_running` column). Idle: vibration ~0.6 m/s^2, temp ~24 degC (rough CIRA idle levels, assumption).

## Fault types (all synthetic)
| anomaly_type | What is injected |
|---|---|
| point | 1-3 samples: vibration +/-25 m/s^2, temp +5 degC |
| contextual | running-level values while the pump is idle (4 min) |
| collective | gradual failure: vibration up to +12 m/s^2, temp up to +4 degC over 30 min |
| multivariate | 10 min where temp stops following the load cycle; each value stays in its normal range |
| missing | 10-30 s of readings dropped (NaN in CSV, not published to MQTT) |

## Output files (`output/`, not committed)
- `simulated_readings.csv`: `device_id, time, vibration, temp, label, anomaly_type, is_running, source`. `label` 0/1, `anomaly_type` is `none` or one of the types above, `source` is `sim`.
- `injections.csv`: `device_id, anomaly_type, start, end, n_samples, seed`, one row per injected fault.
- `simulated_messages.jsonl`: one message per reading (`factory/line1/{device_id}/telemetry`).
- `simulation_plot.png`: faults shaded by type.

## Notes
- Baseline and noise come from one CIRA session (2024-06-11 10:50-11:21 UTC); cycle amplitude, idle values and fault sizes are assumptions.
- CIRA has no fault labels, so every fault here is synthetic.

## N2: MQTT replay publisher
Start the broker first (see `broker/README.md`), then from `simulator/`:
```
$env:MQTT_PASSWORD="<publisher password>"
python replay_publisher.py --scenario normal --speed 1
python replay_publisher.py --scenario faults --speed 10
```
- pump1 replays CIRA pump A (`data/cleaned`); pump2 and pump3 are simulated. `--pump1 sim` simulates all three.
- Other options: `--qos 0|1|2`, `--hours`, `--seed`, `--host`, `--port`, `--username`.
- Timestamps are re-stamped to the present, keep 1 s data spacing and are never in the future.
