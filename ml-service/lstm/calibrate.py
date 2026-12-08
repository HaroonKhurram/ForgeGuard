"""Task I6 (Remaining 5%, Milestone 3): Normal-validation threshold calibration.

Loads the tuned LSTM Autoencoder (lstm_ae_best.pt) and saved train-only StandardScaler
(scaler.joblib), evaluates per-window reconstruction errors (MSE and MAE) strictly on
the normal-only chronological validation split, computes candidate thresholds
(95th percentile, 99th percentile, mean + k*std), saves threshold_distribution.png,
and writes the finalized model_meta.json artifact package.
"""
from __future__ import annotations

import argparse
import json
import logging
from datetime import datetime, timezone
from pathlib import Path

import joblib
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
import torch

try:
    from .dataset import DataConfig, REPO_ROOT, load_and_filter_normal_file, slice_segment_windows
    from .model import LSTMAutoencoder
    from .train import resolve_device
except ImportError:
    from dataset import DataConfig, REPO_ROOT, load_and_filter_normal_file, slice_segment_windows  # type: ignore[no-redef]
    from model import LSTMAutoencoder  # type: ignore[no-redef]
    from train import resolve_device  # type: ignore[no-redef]

log = logging.getLogger("i6.calibrate")

THRESHOLD_RULES = ("p99", "p95", "mean_plus_k_std")
ERROR_METRICS = ("mse", "mae")


def load_validation_windows_with_saved_scaler(
    data_cfg: DataConfig,
    scaler,
    expected_columns: list[str],
) -> tuple[np.ndarray, dict]:
    """Reconstruct the exact chronological normal validation split and transform with saved scaler."""
    files = data_cfg.resolve_input_files()
    val_blocks: list[np.ndarray] = []
    per_file_val: list[dict] = []

    for path in files:
        df, cols, _ = load_and_filter_normal_file(path, data_cfg.operating_mode)
        if cols != expected_columns:
            raise ValueError(f"{path.name}: columns {cols} do not match saved {expected_columns}")

        split_idx = int(len(df) * data_cfg.train_ratio)
        val_df = df.iloc[split_idx:].reset_index(drop=True)
        val_win, val_info = slice_segment_windows(val_df, cols, data_cfg.seq_len, data_cfg.stride)
        if val_win.shape[0] > 0:
            val_blocks.append(val_win)
        per_file_val.append({"file": path.name, **val_info})

    if not val_blocks:
        raise ValueError("No validation windows available for threshold calibration")

    raw_val = np.concatenate(val_blocks, axis=0)
    num_features = len(expected_columns)
    scaled_val = scaler.transform(raw_val.reshape(-1, num_features)).reshape(raw_val.shape)
    if not np.isfinite(scaled_val).all():
        raise ValueError("Non-finite values found after transforming validation windows")

    return scaled_val, {"total_val_windows": int(scaled_val.shape[0]), "per_file": per_file_val}


def compute_window_errors(
    model: LSTMAutoencoder,
    scaled_windows: np.ndarray,
    device: torch.device,
    batch_size: int = 128,
) -> tuple[np.ndarray, np.ndarray]:
    """Return per-window (mse_errors, mae_errors) arrays of shape (N_val,)."""
    model.eval()
    mse_list: list[np.ndarray] = []
    mae_list: list[np.ndarray] = []

    tensor_all = torch.as_tensor(scaled_windows, dtype=torch.float32)
    with torch.inference_mode():
        for start in range(0, tensor_all.shape[0], batch_size):
            x = tensor_all[start : start + batch_size].to(device)
            x_hat = model(x)
            diff = x_hat - x
            win_mse = torch.mean(diff * diff, dim=(1, 2)).cpu().numpy()
            win_mae = torch.mean(torch.abs(diff), dim=(1, 2)).cpu().numpy()
            mse_list.append(win_mse)
            mae_list.append(win_mae)

    return np.concatenate(mse_list, axis=0), np.concatenate(mae_list, axis=0)


def summarize_thresholds(errors: np.ndarray, std_k: float = 3.0) -> dict[str, float]:
    mean_val = float(np.mean(errors))
    std_val = float(np.std(errors, ddof=0))
    return {
        "mean": round(mean_val, 6),
        "std": round(std_val, 6),
        "median": round(float(np.median(errors)), 6),
        "max": round(float(np.max(errors)), 6),
        "p95": round(float(np.percentile(errors, 95)), 6),
        "p99": round(float(np.percentile(errors, 99)), 6),
        "mean_plus_k_std": round(mean_val + std_k * std_val, 6),
        "std_k": float(std_k),
    }


def save_threshold_plot(
    errors: np.ndarray,
    stats: dict[str, float],
    selected_rule: str,
    selected_threshold: float,
    metric: str,
    out_path: Path,
) -> None:
    fig, ax = plt.subplots(figsize=(9, 5))
    ax.hist(errors, bins=35, alpha=0.65, edgecolor="black", label=f"Normal val windows (N={len(errors)})")

    styles = {
        "p95": ("#1f77b4", "--", f"95th pct = {stats['p95']:.5f}"),
        "p99": ("#d62728", "-", f"99th pct = {stats['p99']:.5f}"),
        "mean_plus_k_std": (
            "#2ca02c",
            "-.",
            f"Mean + {stats['std_k']:g}σ = {stats['mean_plus_k_std']:.5f}",
        ),
    }
    for rule_key, (color, ls, label) in styles.items():
        lw = 2.6 if rule_key == selected_rule else 1.5
        suffix = " [SELECTED]" if rule_key == selected_rule else ""
        ax.axvline(stats[rule_key], color=color, linestyle=ls, linewidth=lw, label=label + suffix)

    ax.set_title(
        f"ForgeGuard I6 — Normal Validation Reconstruction {metric.upper()} Distribution "
        f"(Threshold = {selected_threshold:.5f} via {selected_rule})"
    )
    ax.set_xlabel(f"Window Reconstruction {metric.upper()} (standardized sensor units)")
    ax.set_ylabel("Window Count")
    ax.grid(True, alpha=0.3)
    ax.legend()
    fig.tight_layout()
    fig.savefig(out_path, dpi=150)
    plt.close(fig)


def calibrate_threshold(
    artifacts_dir: Path,
    inputs: list[Path],
    input_dir: Path,
    pattern: str,
    metric: str = "mse",
    rule: str = "p99",
    std_k: float = 3.0,
    device_name: str = "auto",
) -> dict:
    if metric not in ERROR_METRICS:
        raise ValueError(f"metric must be one of {ERROR_METRICS}")
    if rule not in THRESHOLD_RULES:
        raise ValueError(f"rule must be one of {THRESHOLD_RULES}")

    weights_path = artifacts_dir / "lstm_ae_best.pt"
    scaler_path = artifacts_dir / "scaler.joblib"
    meta_path = artifacts_dir / "model_meta.json"

    if not weights_path.exists() or not scaler_path.exists():
        raise FileNotFoundError(
            f"Missing {weights_path.name} or {scaler_path.name} in {artifacts_dir}. Run tune.py first."
        )

    device = resolve_device(device_name)
    ckpt = torch.load(weights_path, map_location=device, weights_only=False)
    scaler = joblib.load(scaler_path)

    arch = ckpt["architecture"]
    feature_columns = list(ckpt["feature_columns"])
    operating_mode = ckpt.get("operating_mode", "running_only")
    stride = int(ckpt.get("stride", 5))
    train_ratio = float(ckpt.get("train_ratio", 0.8))
    model_version = ckpt.get("model_version", "lstm-ae-v1")

    model = LSTMAutoencoder(**arch).to(device)
    model.load_state_dict(ckpt["model_state_dict"])
    model.eval()

    data_cfg = DataConfig(
        inputs=inputs,
        input_dir=input_dir,
        pattern=pattern,
        operating_mode=operating_mode,
        seq_len=int(arch["seq_len"]),
        stride=stride,
        train_ratio=train_ratio,
    )
    scaled_val, val_summary = load_validation_windows_with_saved_scaler(data_cfg, scaler, feature_columns)
    mse_errors, mae_errors = compute_window_errors(model, scaled_val, device=device)

    mse_stats = summarize_thresholds(mse_errors, std_k=std_k)
    mae_stats = summarize_thresholds(mae_errors, std_k=std_k)

    active_errors = mse_errors if metric == "mse" else mae_errors
    active_stats = mse_stats if metric == "mse" else mae_stats
    chosen_threshold = float(active_stats[rule])
    val_tail_rate = round(float(np.mean(active_errors > chosen_threshold)), 6)

    plot_path = artifacts_dir / "threshold_distribution.png"
    errors_csv_path = artifacts_dir / "validation_errors.csv"

    save_threshold_plot(active_errors, active_stats, rule, chosen_threshold, metric, plot_path)
    pd.DataFrame(
        {
            "window_idx": np.arange(len(mse_errors)),
            "reconstruction_mse": np.round(mse_errors, 6),
            "reconstruction_mae": np.round(mae_errors, 6),
        }
    ).to_csv(errors_csv_path, index=False)

    meta = json.loads(meta_path.read_text(encoding="utf-8")) if meta_path.exists() else {}
    meta.update(
        {
            "model_version": model_version,
            "calibrated_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
            "feature_columns": feature_columns,
            "num_features": int(arch["num_features"]),
            "seq_len": int(arch["seq_len"]),
            "operating_mode": operating_mode,
            "hyperparameters": meta.get("hyperparameters", arch),
            "split_summary": meta.get("split_summary", val_summary),
            "error_metric": metric,
            "threshold_rule": rule,
            "threshold": chosen_threshold,
            "normal_val_exceedance_rate": val_tail_rate,
            "candidate_thresholds": {
                "mse": mse_stats,
                "mae": mae_stats,
            },
            "artifacts": {
                **meta.get("artifacts", {}),
                "weights": weights_path.name,
                "scaler": scaler_path.name,
                "threshold_plot": plot_path.name,
                "validation_errors_csv": errors_csv_path.name,
            },
        }
    )
    meta_path.write_text(json.dumps(meta, indent=2), encoding="utf-8")

    log.info(
        "Calibrated %s threshold (%s) on %d normal val windows: threshold=%.6f (val exceedance=%.2f%%) -> %s",
        metric.upper(),
        rule,
        len(active_errors),
        chosen_threshold,
        val_tail_rate * 100.0,
        meta_path,
    )
    return meta


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    p = argparse.ArgumentParser(description="ForgeGuard Task I6: threshold calibration on normal val split")
    p.add_argument("--artifacts-dir", type=Path, default=REPO_ROOT / "ml-service" / "lstm" / "artifacts")
    p.add_argument("--inputs", type=Path, nargs="+", default=[])
    p.add_argument("--input-dir", type=Path, default=REPO_ROOT / "data")
    p.add_argument("--pattern", default="A_*_normal.csv")
    p.add_argument("--metric", default="mse", choices=ERROR_METRICS)
    p.add_argument("--rule", default="p99", choices=THRESHOLD_RULES)
    p.add_argument("--std-k", type=float, default=3.0)
    p.add_argument("--device", default="auto", choices=("auto", "cpu", "cuda"))
    return p.parse_args(argv)


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(levelname)s %(message)s")
    args = parse_args()
    calibrate_threshold(
        artifacts_dir=args.artifacts_dir,
        inputs=args.inputs,
        input_dir=args.input_dir,
        pattern=args.pattern,
        metric=args.metric,
        rule=args.rule,
        std_k=args.std_k,
        device_name=args.device,
    )
