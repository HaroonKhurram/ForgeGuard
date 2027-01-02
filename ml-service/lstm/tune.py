"""Task I6 (Remaining 5%, Milestone 3): Hyperparameter tuning on normal-only CIRA windows.

Sweeps candidate LSTM Autoencoder configurations strictly on normal-only validation
reconstruction MSE (never using synthetic fault data), logs every trial to CSV and JSON,
and packages the winning model weights (lstm_ae_best.pt), train-only StandardScaler
(scaler.joblib), and initial model metadata (model_meta.json).
"""
from __future__ import annotations

import argparse
import csv
import itertools
import json
import logging
import platform
import time
from dataclasses import asdict, dataclass
from datetime import datetime, timezone
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
import sklearn
import torch
import torch.nn as nn

try:
    from .dataset import DataConfig, OPERATING_MODES, PreparedData, REPO_ROOT, build_dataloaders
    from .model import LSTMAutoencoder
    from .train import resolve_device, run_epoch, save_loss_plot, set_reproducible_seed
except ImportError:
    from dataset import DataConfig, OPERATING_MODES, PreparedData, REPO_ROOT, build_dataloaders  # type: ignore[no-redef]
    from model import LSTMAutoencoder  # type: ignore[no-redef]
    from train import resolve_device, run_epoch, save_loss_plot, set_reproducible_seed  # type: ignore[no-redef]

log = logging.getLogger("i6.tune")


@dataclass(frozen=True)
class TrialSpec:
    seq_len: int
    hidden_dim: int
    latent_dim: int
    num_layers: int
    lr: float
    dropout: float = 0.1


DEFAULT_SWEEP: tuple[TrialSpec, ...] = (
    TrialSpec(seq_len=30, hidden_dim=32, latent_dim=8, num_layers=1, lr=1e-3),
    TrialSpec(seq_len=30, hidden_dim=64, latent_dim=16, num_layers=1, lr=1e-3),
    TrialSpec(seq_len=30, hidden_dim=64, latent_dim=16, num_layers=2, lr=1e-3, dropout=0.1),
    TrialSpec(seq_len=30, hidden_dim=96, latent_dim=24, num_layers=1, lr=5e-4),
    TrialSpec(seq_len=60, hidden_dim=64, latent_dim=16, num_layers=1, lr=1e-3),
    TrialSpec(seq_len=60, hidden_dim=96, latent_dim=24, num_layers=2, lr=5e-4, dropout=0.1),
)


@dataclass
class TuneConfig:
    inputs: list[Path]
    input_dir: Path = REPO_ROOT / "data"
    pattern: str = "A_*_normal.csv"
    operating_mode: str = "running_only"
    stride: int = 5
    train_ratio: float = 0.8
    batch_size: int = 64
    epochs: int = 25
    weight_decay: float = 1e-5
    grad_clip: float = 1.0
    device: str = "auto"
    seed: int = 42
    model_version: str = "lstm-ae-v1"
    artifacts_dir: Path = REPO_ROOT / "ml-service" / "lstm" / "artifacts"
    trials: list[TrialSpec] | None = None


def build_trial_list(
    seq_lens: list[int] | None,
    hidden_dims: list[int] | None,
    latent_dims: list[int] | None,
    num_layers_list: list[int] | None,
    lrs: list[float] | None,
    dropout: float = 0.1,
    max_trials: int | None = None,
) -> list[TrialSpec]:
    """Build explicit Cartesian grid if CLI lists are supplied, else use DEFAULT_SWEEP."""
    if any(x is not None for x in (seq_lens, hidden_dims, latent_dims, num_layers_list, lrs)):
        grid = [
            TrialSpec(
                seq_len=s,
                hidden_dim=h,
                latent_dim=l,
                num_layers=nl,
                lr=lr,
                dropout=dropout if nl > 1 else 0.0,
            )
            for s, h, l, nl, lr in itertools.product(
                seq_lens or [30],
                hidden_dims or [64],
                latent_dims or [16],
                num_layers_list or [1],
                lrs or [1e-3],
            )
            if l <= h
        ]
    else:
        grid = list(DEFAULT_SWEEP)

    return grid[:max_trials] if max_trials is not None else grid


def run_tuning(cfg: TuneConfig) -> dict:
    """Run reproducible hyperparameter sweep on normal-only CIRA data and save best model."""
    trials = cfg.trials if cfg.trials else list(DEFAULT_SWEEP)
    if not trials:
        raise ValueError("Trial list cannot be empty")

    device = resolve_device(cfg.device)
    cfg.artifacts_dir.mkdir(parents=True, exist_ok=True)

    # Cache prepared dataloaders per seq_len so data loading/scaling runs once per window length
    data_cache: dict[int, PreparedData] = {}
    for seq_len in sorted({t.seq_len for t in trials}):
        d_cfg = DataConfig(
            inputs=cfg.inputs,
            input_dir=cfg.input_dir,
            pattern=cfg.pattern,
            operating_mode=cfg.operating_mode,
            seq_len=seq_len,
            stride=cfg.stride,
            train_ratio=cfg.train_ratio,
            batch_size=cfg.batch_size,
            seed=cfg.seed,
        )
        data_cache[seq_len] = build_dataloaders(d_cfg)

    criterion = nn.MSELoss()
    trial_records: list[dict] = []

    best_overall_mse = float("inf")
    best_state_dict: dict | None = None
    best_arch: dict | None = None
    best_history: list[dict] = []
    best_trial_record: dict | None = None
    best_prepared: PreparedData | None = None

    for idx, spec in enumerate(trials, start=1):
        set_reproducible_seed(cfg.seed)
        prepared = data_cache[spec.seq_len]
        num_features = len(prepared.feature_columns)

        model = LSTMAutoencoder(
            seq_len=spec.seq_len,
            num_features=num_features,
            hidden_dim=spec.hidden_dim,
            latent_dim=spec.latent_dim,
            num_layers=spec.num_layers,
            dropout=spec.dropout,
        ).to(device)

        optimizer = torch.optim.Adam(model.parameters(), lr=spec.lr, weight_decay=cfg.weight_decay)
        params = sum(p.numel() for p in model.parameters() if p.requires_grad)

        t0 = time.perf_counter()
        trial_best_val = float("inf")
        trial_best_epoch = 0
        trial_best_weights: dict | None = None
        history: list[dict] = []

        for epoch in range(1, cfg.epochs + 1):
            ep_t0 = time.perf_counter()
            train_mse = run_epoch(
                model, prepared.train_loader, criterion, device, optimizer=optimizer, grad_clip=cfg.grad_clip
            )
            val_mse = run_epoch(model, prepared.val_loader, criterion, device, optimizer=None)
            is_best_ep = val_mse < trial_best_val
            if is_best_ep:
                trial_best_val = val_mse
                trial_best_epoch = epoch
                trial_best_weights = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}

            history.append(
                {
                    "epoch": epoch,
                    "train_mse": round(train_mse, 6),
                    "val_mse": round(val_mse, 6),
                    "epoch_time_s": round(time.perf_counter() - ep_t0, 4),
                    "is_best": int(is_best_ep),
                }
            )

        elapsed = time.perf_counter() - t0
        record = {
            "trial_id": idx,
            "seq_len": spec.seq_len,
            "hidden_dim": spec.hidden_dim,
            "latent_dim": spec.latent_dim,
            "num_layers": spec.num_layers,
            "dropout": model.dropout,
            "lr": spec.lr,
            "trainable_params": params,
            "train_windows": prepared.train_shape[0],
            "val_windows": prepared.val_shape[0],
            "best_epoch": trial_best_epoch,
            "best_val_mse": round(trial_best_val, 6),
            "final_train_mse": history[-1]["train_mse"],
            "final_val_mse": history[-1]["val_mse"],
            "elapsed_s": round(elapsed, 3),
            "is_winner": 0,
        }
        trial_records.append(record)

        log.info(
            "Trial %02d/%02d | T=%d H=%d L=%d layers=%d lr=%g | best_val_mse=%.6f (ep %d) | %.2fs",
            idx,
            len(trials),
            spec.seq_len,
            spec.hidden_dim,
            spec.latent_dim,
            spec.num_layers,
            spec.lr,
            trial_best_val,
            trial_best_epoch,
            elapsed,
        )

        if trial_best_val < best_overall_mse and trial_best_weights is not None:
            best_overall_mse = trial_best_val
            best_state_dict = trial_best_weights
            best_arch = model.architecture_config()
            best_history = history
            best_trial_record = record
            best_prepared = prepared

    assert best_state_dict is not None and best_arch is not None
    assert best_trial_record is not None and best_prepared is not None
    best_trial_record["is_winner"] = 1

    weights_path = cfg.artifacts_dir / "lstm_ae_best.pt"
    scaler_path = cfg.artifacts_dir / "scaler.joblib"
    trials_csv_path = cfg.artifacts_dir / "tuning_results.csv"
    trials_json_path = cfg.artifacts_dir / "tuning_results.json"
    best_plot_path = cfg.artifacts_dir / "best_loss_curve.png"
    meta_path = cfg.artifacts_dir / "model_meta.json"

    torch.save(
        {
            "task": "I6_milestone3_tuned",
            "model_version": cfg.model_version,
            "model_state_dict": best_state_dict,
            "architecture": best_arch,
            "feature_columns": best_prepared.feature_columns,
            "operating_mode": cfg.operating_mode,
            "stride": cfg.stride,
            "train_ratio": cfg.train_ratio,
            "best_trial": best_trial_record,
            "seed": cfg.seed,
        },
        weights_path,
    )
    joblib.dump(best_prepared.scaler, scaler_path)

    fieldnames = list(trial_records[0].keys())
    with trials_csv_path.open("w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=fieldnames)
        writer.writeheader()
        writer.writerows(trial_records)

    save_loss_plot(best_history, best_plot_path, cfg.operating_mode, best_arch["seq_len"])

    sweep_payload = {
        "task": "I6 — Hyperparameter Tuning (Normal-Only Validation MSE)",
        "created_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "model_version": cfg.model_version,
        "operating_mode": cfg.operating_mode,
        "epochs_per_trial": cfg.epochs,
        "batch_size": cfg.batch_size,
        "stride_seconds": cfg.stride,
        "train_ratio_per_file": cfg.train_ratio,
        "seed": cfg.seed,
        "device": str(device),
        "n_trials": len(trial_records),
        "winning_trial": best_trial_record,
        "trials": trial_records,
    }
    trials_json_path.write_text(json.dumps(sweep_payload, indent=2), encoding="utf-8")

    # Write pre-calibration model_meta.json (calibrate.py adds calibrated threshold fields)
    existing_threshold = None
    if meta_path.exists():
        try:
            old = json.loads(meta_path.read_text(encoding="utf-8"))
            if old.get("hyperparameters", {}).get("seq_len") == best_arch["seq_len"]:
                existing_threshold = old.get("threshold")
        except Exception:
            existing_threshold = None

    meta = {
        "model_version": cfg.model_version,
        "created_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "feature_columns": best_prepared.feature_columns,
        "num_features": best_arch["num_features"],
        "seq_len": best_arch["seq_len"],
        "operating_mode": cfg.operating_mode,
        "hyperparameters": {
            **best_arch,
            "lr": best_trial_record["lr"],
            "weight_decay": cfg.weight_decay,
            "grad_clip": cfg.grad_clip,
            "batch_size": cfg.batch_size,
            "epochs": cfg.epochs,
            "best_epoch": best_trial_record["best_epoch"],
            "best_val_mse": best_trial_record["best_val_mse"],
            "trainable_params": best_trial_record["trainable_params"],
        },
        "split_summary": best_prepared.split_summary,
        "threshold": existing_threshold,
        "error_metric": "mse",
        "threshold_rule": None,
        "artifacts": {
            "weights": weights_path.name,
            "scaler": scaler_path.name,
            "tuning_csv": trials_csv_path.name,
            "tuning_json": trials_json_path.name,
            "loss_curve": best_plot_path.name,
        },
        "software": {
            "python": platform.python_version(),
            "torch": torch.__version__,
            "numpy": np.__version__,
            "pandas": pd.__version__,
            "scikit_learn": sklearn.__version__,
        },
    }
    meta_path.write_text(json.dumps(meta, indent=2), encoding="utf-8")

    log.info(
        "Winner: Trial #%d (T=%d, H=%d, L=%d, layers=%d, lr=%g) | best_val_mse=%.6f -> saved %s",
        best_trial_record["trial_id"],
        best_arch["seq_len"],
        best_arch["hidden_dim"],
        best_arch["latent_dim"],
        best_arch["num_layers"],
        best_trial_record["lr"],
        best_trial_record["best_val_mse"],
        weights_path,
    )
    return sweep_payload


def parse_args(argv: list[str] | None = None) -> TuneConfig:
    d = TuneConfig(inputs=[])
    p = argparse.ArgumentParser(description="ForgeGuard Task I6: LSTM Autoencoder hyperparameter tuning")
    p.add_argument("--inputs", type=Path, nargs="+", default=[], help="explicit normal-only CIRA CSV files")
    p.add_argument("--input-dir", type=Path, default=d.input_dir)
    p.add_argument("--pattern", default=d.pattern)
    p.add_argument("--operating-mode", default=d.operating_mode, choices=OPERATING_MODES)
    p.add_argument("--stride", type=int, default=d.stride)
    p.add_argument("--train-ratio", type=float, default=d.train_ratio)
    p.add_argument("--batch-size", type=int, default=d.batch_size)
    p.add_argument("--epochs", type=int, default=d.epochs)
    p.add_argument("--seq-lens", type=int, nargs="+", default=None)
    p.add_argument("--hidden-dims", type=int, nargs="+", default=None)
    p.add_argument("--latent-dims", type=int, nargs="+", default=None)
    p.add_argument("--num-layers", type=int, nargs="+", default=None)
    p.add_argument("--lrs", type=float, nargs="+", default=None)
    p.add_argument("--dropout", type=float, default=0.1)
    p.add_argument("--max-trials", type=int, default=None)
    p.add_argument("--model-version", default=d.model_version)
    p.add_argument("--artifacts-dir", type=Path, default=d.artifacts_dir)
    p.add_argument("--device", default=d.device, choices=("auto", "cpu", "cuda"))
    p.add_argument("--seed", type=int, default=d.seed)

    a = p.parse_args(argv)
    trials = build_trial_list(
        seq_lens=a.seq_lens,
        hidden_dims=a.hidden_dims,
        latent_dims=a.latent_dims,
        num_layers_list=a.num_layers,
        lrs=a.lrs,
        dropout=a.dropout,
        max_trials=a.max_trials,
    )
    return TuneConfig(
        inputs=a.inputs,
        input_dir=a.input_dir,
        pattern=a.pattern,
        operating_mode=a.operating_mode,
        stride=a.stride,
        train_ratio=a.train_ratio,
        batch_size=a.batch_size,
        epochs=a.epochs,
        device=a.device,
        seed=a.seed,
        model_version=a.model_version,
        artifacts_dir=a.artifacts_dir,
        trials=trials,
    )


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(levelname)s %(message)s")
    run_tuning(parse_args())
