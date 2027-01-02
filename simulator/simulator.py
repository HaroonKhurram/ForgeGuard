"""
ForgeGuard simulator: I1a (normal behaviour) + I1b (fault injection).

Normal behaviour is calibrated from the CIRA pump A recording (task I2/I3):
    vibration = A_ACR_Pmp.SV  (m/s^2),  temp = A_Temp.PV  (degC)
Each pump has two states, as seen in CIRA: running and idle.

Fault injection (I1b) adds four anomaly types, all synthetic and reproducible
(same --seed gives the same faults):
    point         1-3 sample spike in vibration and temp
    contextual    running-level readings while the pump is idle
    collective    gradual failure: vibration and temp ramp up slowly
    multivariate  both values stay in range but temp stops following the load cycle
    missing       readings dropped (gap), not published to MQTT

Outputs (in --out):
    simulated_readings.csv   device_id,time,vibration,temp,label,anomaly_type,is_running,source
    injections.csv           one row per injected fault (machine, type, start, end, seed ...)
    simulated_messages.jsonl MQTT-style messages per docs/contracts.md (missing rows are skipped)
    simulation_plot.png      with --plot

Run:  python simulator.py --hours 6 --interval 1 --plot
"""
import argparse
import json
from pathlib import Path

import numpy as np
import pandas as pd

# CIRA pump A calibration (window 2024-06-11 10:50:00 to 11:21:24 UTC).
# Cycle amplitude is a synthetic assumption. Idle values are rough CIRA idle levels.
SIGNALS = {
    "vibration": dict(baseline=34.545881, noise_std=1.329521, drift_per_hour=0.0, cycle_amp=0.5),
    "temp":      dict(baseline=39.048618, noise_std=0.027596, drift_per_hour=0.0, cycle_amp=0.2),
}
IDLE = {
    "vibration": dict(baseline=0.6, noise_std=0.05),
    "temp":      dict(baseline=24.0, noise_std=0.03),
}
UNITS = {"vibration": "m/s^2", "temp": "degC"}
CYCLE_SECONDS = 30 * 60
IDLE_START_MIN, IDLE_LEN_MIN = 50, 10     # pump idles minutes 50-60 of every hour

# How many faults per machine per 6 hours (scaled by --hours).
FAULT_PLAN = {"point": 5, "collective": 1, "multivariate": 2, "contextual": 2, "missing": 2}
FAULT_TYPES = list(FAULT_PLAN)


def generate_signal(n, interval_s, baseline, noise_std, drift_per_hour, cycle_amp, rng):
    """Return (clean, drift, noisy) arrays of length n."""
    t_s = np.arange(n) * interval_s
    drift = drift_per_hour * (t_s / 3600.0)
    cycle = cycle_amp * np.sin(2 * np.pi * t_s / CYCLE_SECONDS)
    clean = baseline + drift + cycle
    noisy = clean + rng.normal(0.0, noise_std, size=n)
    return clean, drift, noisy


def running_mask(n, interval_s):
    """True while running. Idle block every hour (see IDLE_* constants)."""
    t_min = (np.arange(n) * interval_s / 60.0) % 60
    return ~((t_min >= IDLE_START_MIN) & (t_min < IDLE_START_MIN + IDLE_LEN_MIN))


def simulate(machines, hours, interval_s, start, seed):
    """Normal behaviour only: label 0, anomaly_type 'none'."""
    rng = np.random.default_rng(seed)
    n = int(hours * 3600 / interval_s)
    ts = pd.date_range(start=start, periods=n, freq=f"{interval_s}s", tz="UTC")
    running = running_mask(n, interval_s)
    frames = []
    for m in machines:
        df = pd.DataFrame({"time": ts, "device_id": m})
        for name, cfg in SIGNALS.items():
            cfg = dict(cfg, baseline=cfg["baseline"] * rng.uniform(0.99, 1.01))
            clean, _, noisy = generate_signal(n, interval_s, rng=rng, **cfg)
            idle = IDLE[name]
            idle_vals = idle["baseline"] + rng.normal(0, idle["noise_std"], size=n)
            df[name] = np.where(running, noisy, idle_vals).round(4)
            df[f"{name}_clean"] = np.where(running, clean, idle["baseline"]).round(4)
            df[f"{name}_cycle"] = cfg["cycle_amp"] * np.sin(2 * np.pi * np.arange(n) * interval_s / CYCLE_SECONDS)
        df["is_running"] = running.astype(int)
        df["label"] = 0
        df["anomaly_type"] = "none"
        df["source"] = "sim"
        frames.append(df)
    return pd.concat(frames, ignore_index=True)


def _find_slot(rng, free, length, tries=200):
    """Random start where free[start:start+length] is all True, else None."""
    n = len(free)
    if length >= n:
        return None
    for _ in range(tries):
        s = int(rng.integers(0, n - length))
        if free[s:s + length].all():
            return s
    return None


def inject_faults(df, interval_s, seed, scale=None):
    """Inject the fault types into a normal dataframe.
    Returns (df, injections). Reproducible for a given seed."""
    rng = np.random.default_rng(seed + 1000)
    df = df.copy()
    injections = []
    hours = len(df) * interval_s / 3600.0 / df["device_id"].nunique()
    scale = hours / 6.0 if scale is None else scale
    for m in df["device_id"].unique():
        idx = np.flatnonzero((df["device_id"] == m).to_numpy())
        d = df.iloc[idx]
        n = len(d)
        running = d["is_running"].to_numpy() == 1
        vib = d["vibration"].to_numpy().copy()
        tmp = d["temp"].to_numpy().copy()
        vcyc = d["vibration_cycle"].to_numpy()
        tcyc = d["temp_cycle"].to_numpy()
        types = np.array(["none"] * n, dtype=object)
        free_run = running.copy()            # where non-contextual faults may go
        free_idle = ~running                 # where contextual faults may go
        sec = lambda s: max(1, int(s / interval_s))

        for ftype in FAULT_TYPES:
            count = int(round(FAULT_PLAN[ftype] * scale))
            for _ in range(count):
                if ftype == "point":
                    length = int(rng.integers(1, 4))
                elif ftype == "collective":
                    length = sec(30 * 60)
                elif ftype == "multivariate":
                    length = sec(10 * 60)
                elif ftype == "contextual":
                    length = sec(4 * 60)
                else:                          # missing
                    length = sec(int(rng.integers(10, 31)))
                pool = free_idle if ftype == "contextual" else free_run
                s = _find_slot(rng, pool, length + 2)
                if s is None:
                    continue
                s += 1
                e = s + length               # exclusive
                seg = slice(s, e)
                if ftype == "point":
                    vib[seg] += rng.choice([-1, 1]) * 25.0
                    tmp[seg] += 5.0
                elif ftype == "contextual":
                    vib[seg] = SIGNALS["vibration"]["baseline"] + rng.normal(0, SIGNALS["vibration"]["noise_std"], e - s)
                    tmp[seg] = SIGNALS["temp"]["baseline"] + rng.normal(0, SIGNALS["temp"]["noise_std"], e - s)
                elif ftype == "collective":
                    ramp = np.linspace(0, 1, e - s)
                    vib[seg] += ramp * 12.0      # up to +12 m/s^2
                    tmp[seg] += ramp * 4.0       # up to +4 degC
                elif ftype == "multivariate":
                    tmp[seg] -= 2.0 * tcyc[seg]  # flip temp's relation to the load cycle
                    vib[seg] += 2.0 * vcyc[seg]  # and push vibration the other way
                else:
                    vib[seg] = np.nan
                    tmp[seg] = np.nan
                types[seg] = ftype
                # keep a 1-sample margin so faults do not touch
                free_run[max(0, s - 1):e + 1] = False
                free_idle[max(0, s - 1):e + 1] = False
                injections.append(dict(
                    device_id=m, anomaly_type=ftype,
                    start=d["time"].iloc[s], end=d["time"].iloc[e - 1],
                    n_samples=e - s, seed=seed))
        df.loc[df.index[idx], "vibration"] = np.round(vib, 4)
        df.loc[df.index[idx], "temp"] = np.round(tmp, 4)
        df.loc[df.index[idx], "anomaly_type"] = types
        df.loc[df.index[idx], "label"] = (types != "none").astype(int)
    inj = pd.DataFrame(injections, columns=["device_id", "anomaly_type", "start", "end", "n_samples", "seed"])
    inj = inj.sort_values(["device_id", "start"]).reset_index(drop=True)
    return df, inj


def write_jsonl(df, path, line="line1"):
    """One message per reading, per docs/contracts.md. Missing readings are not published."""
    with open(path, "w", encoding="utf-8") as f:
        for row in df.itertuples(index=False):
            if pd.isna(row.vibration) or pd.isna(row.temp):
                continue
            msg = {
                "topic": f"factory/{line}/{row.device_id}/telemetry",
                "payload": {
                    "device_id": row.device_id,
                    "time": row.time.strftime("%Y-%m-%dT%H:%M:%SZ"),
                    "vibration": float(row.vibration),
                    "temp": float(row.temp),
                },
            }
            f.write(json.dumps(msg) + "\n")


COLORS = {"point": "red", "contextual": "orange", "collective": "purple",
          "multivariate": "green", "missing": "gray"}


def make_plot(df, path, injections=None):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    m = df["device_id"].iloc[0]
    d = df[df["device_id"] == m]
    fig, axes = plt.subplots(2, 1, figsize=(12, 7), sharex=True)
    for ax, name in zip(axes, SIGNALS):
        ax.plot(d["time"], d[name], lw=0.6, alpha=0.8, color="tab:blue")
        ax.set_ylabel(f"{name} ({UNITS[name]})")
        ax.grid(alpha=0.3)
    if injections is not None and len(injections):
        shown = set()
        for r in injections[injections["device_id"] == m].itertuples():
            for ax in axes:
                ax.axvspan(r.start, r.end + pd.Timedelta(seconds=2), color=COLORS[r.anomaly_type],
                           alpha=0.35, label=r.anomaly_type if r.anomaly_type not in shown else None)
            shown.add(r.anomaly_type)
        axes[0].legend(loc="upper left", ncol=5)
    axes[0].set_title(f"Simulated {m} with injected faults (shaded)")
    axes[1].set_xlabel("time (UTC)")
    fig.tight_layout()
    fig.savefig(path, dpi=150)
    plt.close(fig)


CSV_COLUMNS = ["device_id", "time", "vibration", "temp", "label", "anomaly_type", "is_running", "source"]


def main():
    p = argparse.ArgumentParser(description="ForgeGuard simulator with fault injection (I1a + I1b)")
    p.add_argument("--machines", nargs="+", default=["pump1", "pump2", "pump3"])
    p.add_argument("--hours", type=float, default=6)
    p.add_argument("--interval", type=int, default=1, help="seconds between readings")
    p.add_argument("--start", default="2026-11-01T00:00:00")
    p.add_argument("--seed", type=int, default=42)
    p.add_argument("--out", default="output")
    p.add_argument("--no-faults", action="store_true", help="normal data only")
    p.add_argument("--plot", action="store_true")
    a = p.parse_args()
    if a.hours <= 0 or a.interval <= 0:
        p.error("--hours and --interval must be greater than 0")

    out = Path(a.out)
    out.mkdir(parents=True, exist_ok=True)
    df = simulate(a.machines, a.hours, a.interval, a.start, a.seed)
    inj = pd.DataFrame(columns=["device_id", "anomaly_type", "start", "end", "n_samples", "seed"])
    if not a.no_faults:
        df, inj = inject_faults(df, a.interval, a.seed)

    fmt = "%Y-%m-%dT%H:%M:%SZ"
    df[CSV_COLUMNS].to_csv(out / "simulated_readings.csv", index=False, date_format=fmt)
    inj.to_csv(out / "injections.csv", index=False, date_format=fmt)
    write_jsonl(df, out / "simulated_messages.jsonl")
    if a.plot:
        make_plot(df, out / "simulation_plot.png", inj)
    print(f"{len(df)} rows, {len(inj)} injected faults -> {out.resolve()}")
    if len(inj):
        print(inj.groupby("anomaly_type").size().to_string())


if __name__ == "__main__":
    main()
