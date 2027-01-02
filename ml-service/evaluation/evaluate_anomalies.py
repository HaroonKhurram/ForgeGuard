"""Task I7 (Amaan Mohsin, Milestone 4 — 4%):
Evaluate point, contextual, collective, and multivariate anomaly categories on a
documented chronological train/validation/test split; report Precision, Recall,
F1-score, and 2x2 Confusion Matrices (overall and per anomaly category).

Standalone on main (uses ml-service/lstm and simulator/ when integrated, or built-in
equivalent CIRA-calibrated generator and PyTorch LSTMAutoencoder on isolated main).
"""
from __future__ import annotations

import argparse
from dataclasses import asdict, dataclass
import json
import logging
from pathlib import Path
import sys
from typing import Any

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
from sklearn.ensemble import IsolationForest
from sklearn.metrics import confusion_matrix, f1_score, precision_score, recall_score
import torch
import torch.nn as nn
from torch.utils.data import DataLoader, TensorDataset

THIS_DIR = Path(__file__).resolve().parent
ML_SERVICE_DIR = THIS_DIR.parent
REPO_ROOT = ML_SERVICE_DIR.parent

for p in (str(ML_SERVICE_DIR / "lstm"), str(REPO_ROOT / "simulator")):
    if p not in sys.path:
        sys.path.insert(0, p)

try:
    from model import LSTMAutoencoder  # type: ignore
except ImportError:
    class LSTMAutoencoder(nn.Module):
        """Sequence-to-sequence PyTorch LSTM Autoencoder (same architecture as Task I6)."""

        def __init__(
            self,
            seq_len: int,
            num_features: int,
            hidden_dim: int = 48,
            latent_dim: int = 12,
            num_layers: int = 1,
        ) -> None:
            super().__init__()
            self.seq_len = seq_len
            self.encoder = nn.LSTM(num_features, hidden_dim, num_layers=num_layers, batch_first=True)
            self.bottleneck = nn.Linear(hidden_dim, latent_dim)
            self.decoder = nn.LSTM(latent_dim, hidden_dim, num_layers=num_layers, batch_first=True)
            self.reconstruction = nn.Linear(hidden_dim, num_features)

        def forward(self, x: torch.Tensor) -> torch.Tensor:
            _, (h_n, _) = self.encoder(x)
            z = self.bottleneck(h_n[-1]).unsqueeze(1).expand(-1, self.seq_len, -1).contiguous()
            dec, _ = self.decoder(z)
            return self.reconstruction(dec)

try:
    import simulator as _sim_mod  # type: ignore
except ImportError:
    _sim_mod = None

LOGGER = logging.getLogger("forgeguard.i7")
ANOMALY_CATEGORIES: tuple[str, ...] = ("point", "contextual", "collective", "multivariate")
CYCLE_SECONDS = 30 * 60.0


@dataclass
class EvalConfig:
    hours: float = 18.0
    interval_s: int = 1
    seed: int = 42
    window_size: int = 30
    stride: int = 10
    train_frac: float = 0.50
    val_frac: float = 0.15
    hidden_dim: int = 48
    latent_dim: int = 12
    num_layers: int = 1
    epochs: int = 22
    batch_size: int = 128
    learning_rate: float = 2e-3
    threshold_percentile: float = 99.5
    artifacts_dir: Path = THIS_DIR / "artifacts"


@dataclass
class PumpRegimeStats:
    run_vib_mean: float
    run_vib_std: float
    run_temp_mean: float
    run_temp_std: float
    idle_vib_mean: float
    idle_vib_std: float
    idle_temp_mean: float
    idle_temp_std: float


def set_seed(seed: int) -> None:
    np.random.seed(seed)
    torch.manual_seed(seed)


def _builtin_simulate_and_inject(
    machines: list[str], hours: float, interval_s: int, seed: int
) -> tuple[pd.DataFrame, pd.DataFrame]:
    """CIRA-calibrated 1 Hz multi-pump stream + four-category fault injection."""
    signals = {
        "vibration": dict(baseline=34.545881, noise_std=1.329521, cycle_amp=0.5),
        "temp": dict(baseline=39.048618, noise_std=0.027596, cycle_amp=0.2),
    }
    idle_cfg = {"vibration": (0.6, 0.05), "temp": (24.0, 0.03)}
    fault_plan = {"point": 5, "collective": 1, "multivariate": 2, "contextual": 2}

    rng = np.random.default_rng(seed)
    n = int(hours * 3600 / interval_s)
    ts = pd.date_range(start="2026-11-01T00:00:00", periods=n, freq=f"{interval_s}s", tz="UTC")
    t_s = np.arange(n) * interval_s
    t_min = (t_s / 60.0) % 60
    running = ~((t_min >= 50) & (t_min < 60))

    frames = []
    for m in machines:
        d = pd.DataFrame({"time": ts, "device_id": m})
        for name, cfg in signals.items():
            base = cfg["baseline"] * rng.uniform(0.99, 1.01)
            cyc = cfg["cycle_amp"] * np.sin(2.0 * np.pi * t_s / CYCLE_SECONDS)
            noisy = base + cyc + rng.normal(0.0, cfg["noise_std"], size=n)
            ib, istd = idle_cfg[name]
            idle_vals = ib + rng.normal(0.0, istd, size=n)
            d[name] = np.where(running, noisy, idle_vals).round(4)
            d[f"{name}_cycle"] = cyc
        d["is_running"] = running.astype(int)
        d["label"] = 0
        d["anomaly_type"] = "none"
        frames.append(d)
    df = pd.concat(frames, ignore_index=True)

    irng = np.random.default_rng(seed + 1000)
    scale = hours / 6.0
    injections = []
    for m in machines:
        idx = np.flatnonzero((df["device_id"] == m).to_numpy())
        sub = df.iloc[idx]
        run_m = sub["is_running"].to_numpy() == 1
        vib = sub["vibration"].to_numpy().copy()
        tmp = sub["temp"].to_numpy().copy()
        vcyc = sub["vibration_cycle"].to_numpy()
        tcyc = sub["temp_cycle"].to_numpy()
        types = np.array(["none"] * len(sub), dtype=object)
        free_run = run_m.copy()
        free_idle = ~run_m

        for ftype, base_cnt in fault_plan.items():
            cnt = max(1, int(round(base_cnt * scale)))
            for _ in range(cnt):
                length = (
                    int(irng.integers(1, 4)) if ftype == "point"
                    else max(1, int(1800 / interval_s)) if ftype == "collective"
                    else max(1, int(600 / interval_s)) if ftype == "multivariate"
                    else max(1, int(240 / interval_s))
                )
                pool = free_idle if ftype == "contextual" else free_run
                s = None
                for _ in range(200):
                    cand = int(irng.integers(0, len(pool) - length - 2))
                    if pool[cand : cand + length + 2].all():
                        s = cand + 1
                        break
                if s is None:
                    continue
                e = s + length
                seg = slice(s, e)
                if ftype == "point":
                    vib[seg] += irng.choice([-1, 1]) * 25.0
                    tmp[seg] += 5.0
                elif ftype == "contextual":
                    vib[seg] = signals["vibration"]["baseline"] + irng.normal(0, signals["vibration"]["noise_std"], length)
                    tmp[seg] = signals["temp"]["baseline"] + irng.normal(0, signals["temp"]["noise_std"], length)
                elif ftype == "collective":
                    ramp = np.linspace(0, 1, length)
                    vib[seg] += ramp * 12.0
                    tmp[seg] += ramp * 4.0
                elif ftype == "multivariate":
                    tmp[seg] -= 2.0 * tcyc[seg]
                    vib[seg] += 2.0 * vcyc[seg]
                types[seg] = ftype
                free_run[max(0, s - 1) : e + 1] = False
                free_idle[max(0, s - 1) : e + 1] = False
                injections.append(dict(device_id=m, anomaly_type=ftype, start=sub["time"].iloc[s], end=sub["time"].iloc[e - 1], n_samples=length, seed=seed))

        df.loc[df.index[idx], "vibration"] = np.round(vib, 4)
        df.loc[df.index[idx], "temp"] = np.round(tmp, 4)
        df.loc[df.index[idx], "anomaly_type"] = types
        df.loc[df.index[idx], "label"] = (types != "none").astype(int)

    return df.reset_index(drop=True), pd.DataFrame(injections)


def generate_evaluation_dataset(cfg: EvalConfig) -> tuple[pd.DataFrame, pd.DataFrame]:
    machines = ["pump1", "pump2", "pump3"]
    if _sim_mod is not None and hasattr(_sim_mod, "simulate"):
        base = _sim_mod.simulate(machines=machines, hours=cfg.hours, interval_s=cfg.interval_s, start="2026-11-01T00:00:00", seed=cfg.seed)
        df, injections = _sim_mod.inject_faults(base, interval_s=cfg.interval_s, seed=cfg.seed)
        df = df.dropna(subset=["vibration", "temp"]).reset_index(drop=True)
        return df, injections
    return _builtin_simulate_and_inject(machines, cfg.hours, cfg.interval_s, cfg.seed)


def assign_chronological_splits(df: pd.DataFrame, train_frac: float, val_frac: float) -> pd.DataFrame:
    if train_frac <= 0 or val_frac <= 0 or train_frac + val_frac >= 1.0:
        raise ValueError("train_frac and val_frac must be > 0 and sum to < 1.0")
    out = []
    for _, g in df.groupby("device_id", sort=True):
        g = g.sort_values("time").reset_index(drop=True)
        n = len(g)
        i_tr, i_va = int(n * train_frac), int(n * (train_frac + val_frac))
        splits = np.empty(n, dtype=object)
        splits[:i_tr] = "train"
        splits[i_tr:i_va] = "val"
        splits[i_va:] = "test"
        g = g.copy()
        g["split"] = splits
        out.append(g)
    return pd.concat(out, ignore_index=True)


def fit_pump_regime_stats(train_normal_df: pd.DataFrame) -> dict[str, PumpRegimeStats]:
    stats: dict[str, PumpRegimeStats] = {}
    for device_id, g in train_normal_df.groupby("device_id", sort=True):
        run = g[g["is_running"] == 1]
        idle = g[g["is_running"] == 0]
        if len(idle) < 5:
            idle = run
        stats[str(device_id)] = PumpRegimeStats(
            run_vib_mean=float(run["vibration"].mean()),
            run_vib_std=max(float(run["vibration"].std(ddof=0)), 1e-4),
            run_temp_mean=float(run["temp"].mean()),
            run_temp_std=max(float(run["temp"].std(ddof=0)), 1e-4),
            idle_vib_mean=float(idle["vibration"].mean()),
            idle_vib_std=max(float(idle["vibration"].std(ddof=0)), 1e-4),
            idle_temp_mean=float(idle["temp"].mean()),
            idle_temp_std=max(float(idle["temp"].std(ddof=0)), 1e-4),
        )
    return stats


def add_engineered_channels(df: pd.DataFrame, stats: dict[str, PumpRegimeStats]) -> pd.DataFrame:
    df = df.copy()
    t0 = df["time"].min()
    elapsed_s = (df["time"] - t0).dt.total_seconds().to_numpy(dtype=np.float64)
    angle = 2.0 * np.pi * elapsed_s / CYCLE_SECONDS
    df["cycle_sin"] = np.sin(angle)
    df["cycle_cos"] = np.cos(angle)

    vib_z = np.zeros(len(df), dtype=np.float64)
    temp_z = np.zeros(len(df), dtype=np.float64)
    vib = df["vibration"].to_numpy()
    tmp = df["temp"].to_numpy()

    for device_id, st in stats.items():
        mask_dev = (df["device_id"] == device_id).to_numpy()
        run_mask = mask_dev & (df["is_running"].to_numpy() == 1)
        idle_mask = mask_dev & (df["is_running"].to_numpy() == 0)
        vib_z[run_mask] = (vib[run_mask] - st.run_vib_mean) / st.run_vib_std
        temp_z[run_mask] = (tmp[run_mask] - st.run_temp_mean) / st.run_temp_std
        vib_z[idle_mask] = (vib[idle_mask] - st.idle_vib_mean) / st.idle_vib_std
        temp_z[idle_mask] = (tmp[idle_mask] - st.idle_temp_mean) / st.idle_temp_std

    df["vib_regime_z"] = vib_z
    df["temp_regime_z"] = temp_z
    return df


def build_split_windows(df: pd.DataFrame, window_size: int, stride: int, interval_s: int = 1) -> dict[str, dict[str, Any]]:
    feature_cols = ["vib_regime_z", "temp_regime_z", "is_running", "cycle_sin", "cycle_cos"]
    raw_cols = ["vibration", "temp", "is_running"]
    partitions: dict[str, dict[str, list[Any]]] = {
        s: {"X": [], "raw": [], "y": [], "category": [], "device_id": [], "start_time": []}
        for s in ("train", "val", "test")
    }

    for (device_id, split), g in df.groupby(["device_id", "split"], sort=True):
        g = g.sort_values("time").reset_index(drop=True)
        dt = g["time"].diff().dt.total_seconds().to_numpy()
        breaks = np.flatnonzero((dt != interval_s) & ~np.isnan(dt))
        starts, ends = np.r_[0, breaks], np.r_[breaks, len(g)]

        feat_arr = g[feature_cols].to_numpy(dtype=np.float32)
        raw_arr = g[raw_cols].to_numpy(dtype=np.float64)
        labels = g["label"].to_numpy(dtype=np.int64)
        anom_types = g["anomaly_type"].to_numpy(dtype=object)
        times = g["time"].to_numpy()
        bucket = partitions[str(split)]

        for seg_s, seg_e in zip(starts, ends):
            if seg_e - seg_s < window_size:
                continue
            for w_s in range(int(seg_s), int(seg_e) - window_size + 1, stride):
                w_e = w_s + window_size
                is_anom = int(labels[w_s:w_e].max() > 0)
                if is_anom == 0:
                    cat = "normal"
                else:
                    fault_types = [t for t in anom_types[w_s:w_e] if t != "none"]
                    vals, counts = np.unique(fault_types, return_counts=True)
                    cat = str(vals[int(np.argmax(counts))])
                bucket["X"].append(feat_arr[w_s:w_e])
                bucket["raw"].append(raw_arr[w_s:w_e])
                bucket["y"].append(is_anom)
                bucket["category"].append(cat)
                bucket["device_id"].append(str(device_id))
                bucket["start_time"].append(str(times[w_s]))

    return {
        split: {
            "X": np.asarray(b["X"], dtype=np.float32),
            "raw": np.asarray(b["raw"], dtype=np.float64),
            "y": np.asarray(b["y"], dtype=np.int64),
            "category": np.asarray(b["category"], dtype=object),
            "device_id": np.asarray(b["device_id"], dtype=object),
            "start_time": np.asarray(b["start_time"], dtype=object),
        }
        for split, b in partitions.items()
    }


def lstm_raw_residuals(model: nn.Module, X: np.ndarray, batch_size: int = 256) -> tuple[np.ndarray, np.ndarray]:
    model.eval()
    mean_res, max_res = [], []
    with torch.no_grad():
        for i in range(0, len(X), batch_size):
            xb = torch.from_numpy(X[i : i + batch_size])
            diff = model(xb) - xb
            mean_res.append(torch.abs(diff.mean(dim=1)).cpu().numpy())
            max_res.append((diff ** 2).max(dim=1).values.cpu().numpy())
    return np.concatenate(mean_res, axis=0), np.concatenate(max_res, axis=0)


def train_and_score_lstm(
    X_train_norm: np.ndarray, X_val_norm: np.ndarray, X_test: np.ndarray, cfg: EvalConfig
) -> tuple[np.ndarray, float, np.ndarray]:
    set_seed(cfg.seed)
    mean = X_train_norm.reshape(-1, X_train_norm.shape[-1]).mean(axis=0, keepdims=True)
    std = X_train_norm.reshape(-1, X_train_norm.shape[-1]).std(axis=0, keepdims=True)
    std = np.where(std < 1e-5, 1.0, std)

    Xtr = ((X_train_norm - mean) / std).astype(np.float32)
    Xva = ((X_val_norm - mean) / std).astype(np.float32)
    Xte = ((X_test - mean) / std).astype(np.float32)

    model = LSTMAutoencoder(
        seq_len=cfg.window_size,
        num_features=Xtr.shape[-1],
        hidden_dim=cfg.hidden_dim,
        latent_dim=cfg.latent_dim,
        num_layers=cfg.num_layers,
    )
    optimizer = torch.optim.Adam(model.parameters(), lr=cfg.learning_rate)
    criterion = nn.MSELoss()
    loader = DataLoader(TensorDataset(torch.from_numpy(Xtr)), batch_size=cfg.batch_size, shuffle=True)

    best_state = None
    best_val = float("inf")
    for _ in range(cfg.epochs):
        model.train()
        for (xb,) in loader:
            optimizer.zero_grad()
            loss = criterion(model(xb), xb)
            loss.backward()
            nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            optimizer.step()
        va_m, va_p = lstm_raw_residuals(model, Xva)
        val_loss = float(va_m.mean() + 0.25 * va_p.mean())
        if val_loss < best_val:
            best_val = val_loss
            best_state = {k: v.detach().clone() for k, v in model.state_dict().items()}

    if best_state is not None:
        model.load_state_dict(best_state)

    va_mean, va_peak = lstm_raw_residuals(model, Xva)
    m_scale = np.maximum(va_mean.std(axis=0, keepdims=True), 1e-4)
    p_scale = np.maximum(np.percentile(va_peak, 95, axis=0, keepdims=True), 1e-4)

    def combine_score(m_err: np.ndarray, p_err: np.ndarray) -> np.ndarray:
        return np.maximum((m_err[:, :2] / m_scale[:, :2]).max(axis=1), (p_err[:, :2] / p_scale[:, :2]).max(axis=1))

    val_scores = combine_score(va_mean, va_peak)
    threshold = float(np.percentile(val_scores, cfg.threshold_percentile))
    te_mean, te_peak = lstm_raw_residuals(model, Xte)
    test_scores = combine_score(te_mean, te_peak)
    return (test_scores > threshold).astype(np.int64), threshold, test_scores


def score_baselines(
    raw_train_norm: np.ndarray, raw_val_norm: np.ndarray, raw_test: np.ndarray, seed: int, percentile: float
) -> dict[str, tuple[np.ndarray, float]]:
    train_flat = raw_train_norm.reshape(-1, 3)
    train_run = train_flat[train_flat[:, 2] == 1]

    vib_lo, vib_hi = train_run[:, 0].mean() - 3.0 * train_run[:, 0].std(), train_run[:, 0].mean() + 3.0 * train_run[:, 0].std()
    tmp_lo, tmp_hi = train_run[:, 1].mean() - 3.0 * train_run[:, 1].std(), train_run[:, 1].mean() + 3.0 * train_run[:, 1].std()

    run_mask_te = raw_test[:, :, 2] == 1
    vib_breach = ((raw_test[:, :, 0] < vib_lo) | (raw_test[:, :, 0] > vib_hi)) & run_mask_te
    tmp_breach = ((raw_test[:, :, 1] < tmp_lo) | (raw_test[:, :, 1] > tmp_hi)) & run_mask_te
    fixed_preds = (vib_breach.any(axis=1) | tmp_breach.any(axis=1)).astype(np.int64)

    def window_z_max(raw: np.ndarray) -> np.ndarray:
        split_idx = max(5, raw.shape[1] - 5)
        hist, tail = raw[:, :split_idx, :2], raw[:, split_idx:, :2]
        return np.abs((tail - hist.mean(axis=1, keepdims=True)) / (hist.std(axis=1, keepdims=True) + 1e-3)).max(axis=(1, 2))

    z_thr = float(np.percentile(window_z_max(raw_val_norm), percentile))
    z_preds = (window_z_max(raw_test) > z_thr).astype(np.int64)

    def summary_feats(raw: np.ndarray) -> np.ndarray:
        v, t = raw[:, :, 0], raw[:, :, 1]
        return np.column_stack([
            v.mean(axis=1), v.std(axis=1), np.percentile(v, 95, axis=1), v.max(axis=1),
            t.mean(axis=1), t.std(axis=1), np.percentile(t, 95, axis=1), t.max(axis=1),
        ])

    F_tr, F_va, F_te = summary_feats(raw_train_norm), summary_feats(raw_val_norm), summary_feats(raw_test)
    mu_f = F_tr.mean(axis=0, keepdims=True)
    sd_f = np.where(F_tr.std(axis=0, keepdims=True) < 1e-6, 1.0, F_tr.std(axis=0, keepdims=True))
    iforest = IsolationForest(n_estimators=150, contamination=0.01, random_state=seed).fit((F_tr - mu_f) / sd_f)
    if_thr = float(np.percentile(-iforest.score_samples((F_va - mu_f) / sd_f), percentile))
    if_preds = (-iforest.score_samples((F_te - mu_f) / sd_f) > if_thr).astype(np.int64)

    return {
        "Fixed Threshold": (fixed_preds, 3.0),
        "Rolling Z-Score": (z_preds, z_thr),
        "Isolation Forest": (if_preds, if_thr),
    }


def compute_binary_metrics(y_true: np.ndarray, y_pred: np.ndarray) -> dict[str, Any]:
    tn, fp, fn, tp = confusion_matrix(y_true, y_pred, labels=[0, 1]).ravel()
    return {
        "TP": int(tp), "FP": int(fp), "FN": int(fn), "TN": int(tn),
        "precision": round(float(precision_score(y_true, y_pred, zero_division=0)), 4),
        "recall": round(float(recall_score(y_true, y_pred, zero_division=0)), 4),
        "f1": round(float(f1_score(y_true, y_pred, zero_division=0)), 4),
        "specificity": round(float(tn / (tn + fp)) if (tn + fp) > 0 else 0.0, 4),
        "confusion_matrix": [[int(tn), int(fp)], [int(fn), int(tp)]],
    }


def save_plots(overall_rows: list[dict[str, Any]], cat_rows: list[dict[str, Any]], path: Path) -> None:
    fig, axes = plt.subplots(2, 3, figsize=(14, 8.5))
    lstm_overall = next(r for r in overall_rows if r["detector"] == "LSTM Autoencoder")
    lstm_cats = {r["category"]: r for r in cat_rows if r["detector"] == "LSTM Autoencoder"}
    panels = [
        ("Overall Test Split (LSTM AE)", lstm_overall),
        ("Point Anomalies vs Normal", lstm_cats["point"]),
        ("Contextual Anomalies vs Normal", lstm_cats["contextual"]),
        ("Collective Anomalies vs Normal", lstm_cats["collective"]),
        ("Multivariate Anomalies vs Normal", lstm_cats["multivariate"]),
    ]
    for ax, (title, m) in zip(axes.flat[:5], panels):
        cm = np.array([[m["TN"], m["FP"]], [m["FN"], m["TP"]]])
        ax.imshow(cm, cmap="Blues")
        for r_i in range(2):
            for c_i in range(2):
                lbl = [["TN", "FP"], ["FN", "TP"]][r_i][c_i]
                ax.text(c_i, r_i, f"{lbl}\n{cm[r_i, c_i]}", ha="center", va="center", fontsize=10, fontweight="bold",
                        color="white" if cm[r_i, c_i] > cm.max() * 0.55 else "#1e293b")
        ax.set_xticks([0, 1], ["Pred Normal (0)", "Pred Anomaly (1)"])
        ax.set_yticks([0, 1], ["True Normal (0)", "True Anomaly (1)"])
        ax.set_title(f"{title}\nP={m['precision']:.3f} | R={m['recall']:.3f} | F1={m['f1']:.3f}", fontsize=10)

    ax6 = axes.flat[5]
    detectors = [r["detector"] for r in overall_rows]
    x = np.arange(len(ANOMALY_CATEGORIES))
    for idx, det in enumerate(detectors):
        f1s = [next(r["f1"] for r in cat_rows if r["detector"] == det and r["category"] == c) for c in ANOMALY_CATEGORIES]
        ax6.bar(x + (idx - 1.5) * 0.20, f1s, width=0.20, label=det)
    ax6.set_xticks(x, [c.capitalize() for c in ANOMALY_CATEGORIES])
    ax6.set_ylim(0, 1.08)
    ax6.set_ylabel("F1-Score")
    ax6.set_title("Per-Category F1 Comparison (Held-Out Test Split)", fontsize=10)
    ax6.grid(axis="y", alpha=0.3)
    ax6.legend(fontsize=8, loc="lower right")
    fig.suptitle("ForgeGuard Task I7 — Four-Category Anomaly Evaluation & Confusion Matrices", fontsize=13, fontweight="bold")
    fig.tight_layout()
    fig.savefig(path, dpi=150)
    plt.close(fig)


def run_evaluation(cfg: EvalConfig | None = None) -> dict[str, Any]:
    cfg = cfg or EvalConfig()
    cfg.artifacts_dir.mkdir(parents=True, exist_ok=True)
    df, injections = generate_evaluation_dataset(cfg)
    df = assign_chronological_splits(df, cfg.train_frac, cfg.val_frac)
    regime_stats = fit_pump_regime_stats(df[(df["split"] == "train") & (df["label"] == 0)])
    df = add_engineered_channels(df, regime_stats)
    windows = build_split_windows(df, cfg.window_size, cfg.stride, cfg.interval_s)
    tr, va, te = windows["train"], windows["val"], windows["test"]
    tr_norm, va_norm = tr["y"] == 0, va["y"] == 0

    for cat in ANOMALY_CATEGORIES:
        if int(np.sum(te["category"] == cat)) == 0:
            raise RuntimeError(f"Held-out test split has 0 windows for category '{cat}'.")

    baselines = score_baselines(tr["raw"][tr_norm], va["raw"][va_norm], te["raw"], cfg.seed, cfg.threshold_percentile)
    lstm_preds, lstm_thr, _ = train_and_score_lstm(tr["X"][tr_norm], va["X"][va_norm], te["X"], cfg)
    all_detectors = [
        ("Fixed Threshold", baselines["Fixed Threshold"][0], baselines["Fixed Threshold"][1]),
        ("Rolling Z-Score", baselines["Rolling Z-Score"][0], baselines["Rolling Z-Score"][1]),
        ("Isolation Forest", baselines["Isolation Forest"][0], baselines["Isolation Forest"][1]),
        ("LSTM Autoencoder", lstm_preds, lstm_thr),
    ]

    overall_rows, category_rows, confusion_payload = [], [], {}
    y_test, cat_test = te["y"], te["category"]
    normal_mask = cat_test == "normal"

    for det_name, preds, thr in all_detectors:
        ov = compute_binary_metrics(y_test, preds)
        overall_rows.append({"detector": det_name, "threshold": round(thr, 6), **{k: v for k, v in ov.items() if k != "confusion_matrix"}})
        confusion_payload[det_name] = {"overall": ov, "categories": {}}
        for cat in ANOMALY_CATEGORIES:
            sub_mask = normal_mask | (cat_test == cat)
            cm_cat = compute_binary_metrics(y_test[sub_mask], preds[sub_mask])
            sup_a, sup_n = int(np.sum(cat_test == cat)), int(np.sum(normal_mask))
            category_rows.append({"detector": det_name, "category": cat, "support_anomalous": sup_a, "support_normal": sup_n,
                                  **{k: v for k, v in cm_cat.items() if k != "confusion_matrix"}})
            confusion_payload[det_name]["categories"][cat] = {"support_anomalous": sup_a, "support_normal": sup_n, **cm_cat}

    pd.DataFrame(overall_rows).to_csv(cfg.artifacts_dir / "i7_overall_metrics.csv", index=False)
    pd.DataFrame(category_rows).to_csv(cfg.artifacts_dir / "i7_category_metrics.csv", index=False)
    save_plots(overall_rows, category_rows, cfg.artifacts_dir / "i7_confusion_matrices.png")

    cfg_dict = asdict(cfg)
    cfg_dict["artifacts_dir"] = str(cfg.artifacts_dir)
    report = {
        "config": cfg_dict,
        "split_summary": {
            "protocol": "Chronological per-pump split (50% train normal-only, 15% val normal-only, 35% untouched test)",
            "hours": cfg.hours, "interval_s": cfg.interval_s, "seed": cfg.seed,
            "window_size": cfg.window_size, "stride": cfg.stride,
            "train_normal_windows": int(np.sum(tr_norm)), "val_normal_windows": int(np.sum(va_norm)),
            "test_total_windows": int(len(y_test)),
            "test_window_counts_by_category": {c: int(np.sum(cat_test == c)) for c in ("normal", *ANOMALY_CATEGORIES)},
            "injected_events_total": int(len(injections)),
        },
        "overall_metrics": overall_rows,
        "category_metrics": category_rows,
        "confusion_matrices": confusion_payload,
    }
    (cfg.artifacts_dir / "i7_evaluation_report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    return report


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(levelname)s %(message)s")
    p = argparse.ArgumentParser(description="Task I7 four-category anomaly evaluation")
    p.add_argument("--hours", type=float, default=18.0)
    p.add_argument("--epochs", type=int, default=22)
    p.add_argument("--seed", type=int, default=42)
    p.add_argument("--out-dir", type=Path, default=THIS_DIR / "artifacts")
    a = p.parse_args()
    rep = run_evaluation(EvalConfig(hours=a.hours, epochs=a.epochs, seed=a.seed, artifacts_dir=a.out_dir))
    print(pd.DataFrame(rep["overall_metrics"]).to_string(index=False))
