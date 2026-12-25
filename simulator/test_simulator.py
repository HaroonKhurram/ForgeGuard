import json
import re
import sys
from datetime import datetime

import numpy as np
import pandas as pd

import simulator as sim
from simulator import generate_signal

MACHINES = ["pump1", "pump2", "pump3"]
TIME_FORMAT = re.compile(r"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$")
START = "2026-11-01T00:00:00"
CFG = dict(baseline=39.0, noise_std=0.03, drift_per_hour=0.0, cycle_amp=0.2)


# ---- generate_signal (I1a) -------------------------------------------------
def make(n=3600, seed=1, **o):
    return generate_signal(n, 1, rng=np.random.default_rng(seed), **dict(CFG, **o))


def test_signal_length_and_seed():
    c, d, x = make(n=500)
    assert len(c) == len(d) == len(x) == 500
    assert np.array_equal(make(seed=7)[2], make(seed=7)[2])
    assert not np.array_equal(make(seed=1)[2], make(seed=2)[2])


def test_zero_noise_gives_clean_signal():
    c, _, x = make(noise_std=0.0)
    assert np.allclose(c, x)


# ---- normal data (I1a) -----------------------------------------------------
def normal(hours=2, seed=1):
    return sim.simulate(MACHINES, hours, 1, START, seed)


def test_normal_is_calibrated_to_cira_units():
    df = normal()
    run = df[df["is_running"] == 1]
    assert abs(run["vibration"].mean() - 34.5) < 1.0     # m/s^2, not 0.4 mm/s
    assert abs(run["temp"].mean() - 39.0) < 0.5


def test_normal_has_idle_and_running_and_no_faults():
    df = normal()
    assert set(df["is_running"]) == {0, 1}
    assert (df["label"] == 0).all() and (df["anomaly_type"] == "none").all()
    assert df[df["is_running"] == 0]["vibration"].max() < 2


# ---- fault injection (I1b) -------------------------------------------------
def faulty(hours=6, seed=42):
    return sim.inject_faults(normal(hours, seed), 1, seed)


def test_all_five_fault_types_injected_for_every_machine():
    _, inj = faulty()
    for m in MACHINES:
        assert set(inj[inj["device_id"] == m]["anomaly_type"]) == set(sim.FAULT_TYPES)


def test_faults_are_reproducible():
    a, ia = faulty(seed=5)
    b, ib = faulty(seed=5)
    pd.testing.assert_frame_equal(ia, ib)
    pd.testing.assert_frame_equal(a, b)
    _, ic = faulty(seed=6)
    assert not ia.equals(ic)


def test_labels_match_injection_metadata():
    df, inj = faulty()
    assert ((df["label"] == 1) == (df["anomaly_type"] != "none")).all()
    for r in inj.itertuples():
        seg = df[(df["device_id"] == r.device_id) & (df["time"] >= r.start) & (df["time"] <= r.end)]
        assert len(seg) == r.n_samples
        assert (seg["anomaly_type"] == r.anomaly_type).all() and (seg["label"] == 1).all()
    assert df["label"].sum() == inj["n_samples"].sum()


def test_point_spike_is_far_from_normal():
    df, _ = faulty()
    pts = df[df["anomaly_type"] == "point"]
    assert (pts["vibration"] - 34.5).abs().min() > 15


def test_contextual_runs_at_running_level_while_idle():
    df, _ = faulty()
    c = df[df["anomaly_type"] == "contextual"]
    assert len(c) > 0 and (c["is_running"] == 0).all()
    assert c["vibration"].mean() > 30


def test_collective_ramps_up():
    df, inj = faulty()
    r = inj[inj["anomaly_type"] == "collective"].iloc[0]
    seg = df[(df["device_id"] == r.device_id) & (df["time"] >= r.start) & (df["time"] <= r.end)]
    q = len(seg) // 5
    assert seg["vibration"].iloc[-q:].mean() > seg["vibration"].iloc[:q].mean() + 5
    assert seg["temp"].iloc[-q:].mean() > seg["temp"].iloc[:q].mean() + 2


def test_multivariate_values_stay_in_normal_range():
    df, _ = faulty()
    mv = df[df["anomaly_type"] == "multivariate"]
    assert len(mv) > 0
    assert mv["temp"].between(38.0, 40.2).all()
    assert mv["vibration"].between(25, 45).all()


def test_missing_rows_are_nan_and_not_published(tmp_path):
    df, _ = faulty()
    miss = df[df["anomaly_type"] == "missing"]
    assert len(miss) > 0 and miss["vibration"].isna().all() and miss["temp"].isna().all()
    path = tmp_path / "m.jsonl"
    sim.write_jsonl(df, path)
    assert len(path.read_text().splitlines()) == len(df) - len(miss)


# ---- contract output -------------------------------------------------------
def test_jsonl_follows_contract(tmp_path):
    df, _ = faulty(hours=1)
    path = tmp_path / "m.jsonl"
    sim.write_jsonl(df, path)
    for line in path.read_text(encoding="utf-8").splitlines():
        msg = json.loads(line)
        p = msg["payload"]
        assert set(p) == {"device_id", "time", "vibration", "temp"}
        assert msg["topic"] == f"factory/line1/{p['device_id']}/telemetry"
        assert TIME_FORMAT.match(p["time"])
        datetime.strptime(p["time"], "%Y-%m-%dT%H:%M:%SZ")


def test_cli_writes_all_outputs(tmp_path, monkeypatch):
    monkeypatch.setattr(sys, "argv", ["simulator.py", "--hours", "1", "--out", str(tmp_path)])
    sim.main()
    csv = pd.read_csv(tmp_path / "simulated_readings.csv")
    assert list(csv.columns) == sim.CSV_COLUMNS
    assert set(csv["device_id"]) == set(MACHINES)
    inj = pd.read_csv(tmp_path / "injections.csv")
    assert list(inj.columns) == ["device_id", "anomaly_type", "start", "end", "n_samples", "seed"]
    assert (tmp_path / "simulated_messages.jsonl").exists()


def test_no_faults_flag(tmp_path, monkeypatch):
    monkeypatch.setattr(sys, "argv", ["simulator.py", "--hours", "1", "--no-faults", "--out", str(tmp_path)])
    sim.main()
    assert (pd.read_csv(tmp_path / "simulated_readings.csv")["label"] == 0).all()
