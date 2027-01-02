"""Task I6 Phase 1: Baseline normal-only training script for the LSTM Autoencoder.

Saves all Milestone 2 evidence artifacts into --output-dir:
  - lstm_ae_baseline.pt   (best validation MSE model checkpoint)
  - scaler.joblib         (StandardScaler fit strictly on chronological train split)
  - train_config.json     (hyperparameters, tensor shapes, selected columns, split counts)
  - training_log.csv      (per-epoch train/val MSE reconstruction loss)
  - loss_curve.png        (train vs. val MSE loss curve)

Scope boundary: Phase 1 baseline reconstruction training only. No anomaly thresholds,
scoring endpoints, baseline detectors, or fault evaluation metrics are computed here.
"""
from __future__ import annotations

import argparse
import csv
import json
import logging
import platform
import random
import time
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

import joblib
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
import sklearn
import torch
import torch.nn as nn

try:
    from .dataset import DataConfig, OPERATING_MODES, REPO_ROOT, build_dataloaders
    from .model import LSTMAutoencoder
except ImportError:
    from dataset import DataConfig, OPERATING_MODES, REPO_ROOT, build_dataloaders  # type: ignore[no-redef]
    from model import LSTMAutoencoder  # type: ignore[no-redef]

log = logging.getLogger("i6.train")


@dataclass
class TrainConfig:
    data: DataConfig = field(default_factory=DataConfig)
    output_dir: Path = REPO_ROOT / "ml-service" / "lstm" / "artifacts"
    hidden_dim: int = 64
    latent_dim: int = 16
    num_layers: int = 1
    dropout: float = 0.0
    epochs: int = 30
    lr: float = 1e-3
    weight_decay: float = 1e-5
    grad_clip: float = 1.0
    device: str = "auto"   # "auto", "cpu", or "cuda"
    seed: int = 42


def set_reproducible_seed(seed: int) -> None:
    """Fix Python, NumPy, and PyTorch random seeds for reproducible baseline runs."""
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)
    if torch.cuda.is_available():
        torch.cuda.manual_seed_all(seed)
    torch.backends.cudnn.deterministic = True
    torch.backends.cudnn.benchmark = False


def resolve_device(requested: str) -> torch.device:
    if requested == "auto":
        return torch.device("cuda" if torch.cuda.is_available() else "cpu")
    if requested == "cuda" and not torch.cuda.is_available():
        raise RuntimeError("CUDA requested via --device cuda, but no CUDA GPU is available")
    return torch.device(requested)


def run_epoch(
    model: nn.Module,
    loader: torch.utils.data.DataLoader,
    criterion: nn.Module,
    device: torch.device,
    optimizer: torch.optim.Optimizer | None = None,
    grad_clip: float = 0.0,
) -> float:
    """Run one training or validation epoch and return sample-weighted mean MSE."""
    is_train = optimizer is not None
    model.train(is_train)
    total_loss = 0.0
    total_samples = 0

    context = torch.enable_grad() if is_train else torch.no_grad()
    with context:
        for batch in loader:
            x = batch.to(device)
            if is_train:
                assert optimizer is not None
                optimizer.zero_grad(set_to_none=True)

            x_hat = model(x)
            loss = criterion(x_hat, x)

            if is_train:
                assert optimizer is not None
                loss.backward()
                if grad_clip > 0.0:
                    nn.utils.clip_grad_norm_(model.parameters(), max_norm=grad_clip)
                optimizer.step()

            batch_n = int(x.shape[0])
            total_loss += float(loss.item()) * batch_n
            total_samples += batch_n

    return total_loss / max(total_samples, 1)


def save_loss_plot(history: list[dict], path: Path, operating_mode: str, seq_len: int) -> None:
    epochs = [row["epoch"] for row in history]
    train_losses = [row["train_mse"] for row in history]
    val_losses = [row["val_mse"] for row in history]

    fig, ax = plt.subplots(figsize=(8, 5))
    ax.plot(epochs, train_losses, label="Train MSE (normal split)", linewidth=2.0)
    ax.plot(epochs, val_losses, label="Validation MSE (normal split)", linewidth=2.0, linestyle="--")
    ax.set_title(f"ForgeGuard I6 Phase 1 — LSTM Autoencoder Reconstruction Loss ({operating_mode}, T={seq_len}s)")
    ax.set_xlabel("Epoch")
    ax.set_ylabel("MSE Reconstruction Loss (standardized units)")
    ax.grid(True, alpha=0.3)
    ax.legend()
    fig.tight_layout()
    fig.savefig(path, dpi=150)
    plt.close(fig)


def train_baseline(cfg: TrainConfig) -> dict:
    """Execute Phase 1 baseline training and write all Milestone 2 artifacts."""
    cfg.data.seed = cfg.seed
    set_reproducible_seed(cfg.seed)
    device = resolve_device(cfg.device)

    prepared = build_dataloaders(cfg.data)
    num_features = len(prepared.feature_columns)

    model = LSTMAutoencoder(
        seq_len=cfg.data.seq_len,
        num_features=num_features,
        hidden_dim=cfg.hidden_dim,
        latent_dim=cfg.latent_dim,
        num_layers=cfg.num_layers,
        dropout=cfg.dropout,
    ).to(device)

    criterion = nn.MSELoss()
    optimizer = torch.optim.Adam(model.parameters(), lr=cfg.lr, weight_decay=cfg.weight_decay)

    cfg.output_dir.mkdir(parents=True, exist_ok=True)
    ckpt_path = cfg.output_dir / "lstm_ae_baseline.pt"
    scaler_path = cfg.output_dir / "scaler.joblib"
    config_path = cfg.output_dir / "train_config.json"
    log_csv_path = cfg.output_dir / "training_log.csv"
    plot_path = cfg.output_dir / "loss_curve.png"

    param_count = sum(p.numel() for p in model.parameters() if p.requires_grad)
    log.info(
        "Training LSTMAutoencoder on %s | params=%d | input=(B=%d, T=%d, F=%d) | train=%d, val=%d",
        device,
        param_count,
        cfg.data.batch_size,
        cfg.data.seq_len,
        num_features,
        prepared.train_shape[0],
        prepared.val_shape[0],
    )

    history: list[dict] = []
    best_val_mse = float("inf")
    best_epoch = 0

    for epoch in range(1, cfg.epochs + 1):
        t0 = time.perf_counter()
        train_mse = run_epoch(
            model, prepared.train_loader, criterion, device, optimizer=optimizer, grad_clip=cfg.grad_clip
        )
        val_mse = run_epoch(model, prepared.val_loader, criterion, device, optimizer=None)
        elapsed = time.perf_counter() - t0

        is_best = val_mse < best_val_mse
        if is_best:
            best_val_mse = val_mse
            best_epoch = epoch
            torch.save(
                {
                    "task": "I6_phase1_baseline",
                    "model_state_dict": model.state_dict(),
                    "architecture": model.architecture_config(),
                    "feature_columns": prepared.feature_columns,
                    "operating_mode": cfg.data.operating_mode,
                    "best_epoch": best_epoch,
                    "best_val_mse": best_val_mse,
                    "seed": cfg.seed,
                },
                ckpt_path,
            )

        row = {
            "epoch": epoch,
            "train_mse": round(train_mse, 6),
            "val_mse": round(val_mse, 6),
            "epoch_time_s": round(elapsed, 4),
            "is_best": int(is_best),
        }
        history.append(row)
        log.info(
            "Epoch %02d/%02d | train_mse=%.6f | val_mse=%.6f | %.2fs%s",
            epoch,
            cfg.epochs,
            train_mse,
            val_mse,
            elapsed,
            " *" if is_best else "",
        )

    joblib.dump(prepared.scaler, scaler_path)

    with log_csv_path.open("w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=["epoch", "train_mse", "val_mse", "epoch_time_s", "is_best"])
        writer.writeheader()
        writer.writerows(history)

    save_loss_plot(history, plot_path, cfg.data.operating_mode, cfg.data.seq_len)

    metadata = {
        "task": "I6 Phase 1 — LSTM Autoencoder Baseline Training (Normal-Only)",
        "created_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "scope_note": (
            "Phase 1 trains normal-data sequence reconstruction only. Threshold calibration "
            "and fault-detection metrics are deferred to Phase 2 and Task I7."
        ),
        "device": str(device),
        "seed": cfg.seed,
        "tensor_shape": {
            "format": "(batch_size, seq_len, num_features)",
            "batch_size": cfg.data.batch_size,
            "seq_len": cfg.data.seq_len,
            "num_features": num_features,
            "train_dataset_shape": list(prepared.train_shape),
            "val_dataset_shape": list(prepared.val_shape),
        },
        "selected_columns": prepared.feature_columns,
        "excluded_ambient_columns": ["Barometer", "Temperature"],
        "hyperparameters": {
            "operating_mode": cfg.data.operating_mode,
            "seq_len_seconds": cfg.data.seq_len,
            "stride_seconds": cfg.data.stride,
            "train_ratio_per_file": cfg.data.train_ratio,
            "batch_size": cfg.data.batch_size,
            "hidden_dim": cfg.hidden_dim,
            "latent_dim": cfg.latent_dim,
            "num_layers": cfg.num_layers,
            "dropout": cfg.dropout if cfg.num_layers > 1 else 0.0,
            "epochs": cfg.epochs,
            "learning_rate": cfg.lr,
            "weight_decay": cfg.weight_decay,
            "grad_clip": cfg.grad_clip,
            "loss_function": "MSELoss",
            "optimizer": "Adam",
            "trainable_parameters": param_count,
        },
        "data_splits": prepared.split_summary,
        "training_summary": {
            "best_epoch": best_epoch,
            "best_val_mse": round(best_val_mse, 6),
            "final_train_mse": history[-1]["train_mse"],
            "final_val_mse": history[-1]["val_mse"],
        },
        "artifacts": {
            "checkpoint": ckpt_path.name,
            "scaler": scaler_path.name,
            "config": config_path.name,
            "training_log": log_csv_path.name,
            "loss_curve": plot_path.name,
        },
        "software": {
            "python": platform.python_version(),
            "torch": torch.__version__,
            "numpy": np.__version__,
            "pandas": pd.__version__,
            "scikit_learn": sklearn.__version__,
        },
    }
    config_path.write_text(json.dumps(metadata, indent=2), encoding="utf-8")
    log.info("Saved Phase 1 artifacts to %s (best_epoch=%d, best_val_mse=%.6f)", cfg.output_dir, best_epoch, best_val_mse)
    return metadata


def parse_args(argv: list[str] | None = None) -> TrainConfig:
    d_data = DataConfig()
    d_train = TrainConfig()

    p = argparse.ArgumentParser(description="ForgeGuard Task I6 Phase 1: LSTM Autoencoder baseline training")
    p.add_argument("--inputs", type=Path, nargs="+", default=[], help="explicit normal CIRA CSV paths")
    p.add_argument("--input-dir", type=Path, default=d_data.input_dir, help="directory containing normal CIRA CSVs")
    p.add_argument("--pattern", default=d_data.pattern, help="filename glob inside --input-dir")
    p.add_argument("--operating-mode", default=d_data.operating_mode, choices=OPERATING_MODES)
    p.add_argument("--seq-len", type=int, default=d_data.seq_len, help="sequence length in seconds at 1 Hz")
    p.add_argument("--stride", type=int, default=d_data.stride, help="window stride in seconds at 1 Hz")
    p.add_argument("--train-ratio", type=float, default=d_data.train_ratio, help="chronological train fraction per file")
    p.add_argument("--batch-size", type=int, default=d_data.batch_size)
    p.add_argument("--hidden-dim", type=int, default=d_train.hidden_dim)
    p.add_argument("--latent-dim", type=int, default=d_train.latent_dim)
    p.add_argument("--num-layers", type=int, default=d_train.num_layers)
    p.add_argument("--dropout", type=float, default=d_train.dropout)
    p.add_argument("--epochs", type=int, default=d_train.epochs)
    p.add_argument("--lr", type=float, default=d_train.lr)
    p.add_argument("--weight-decay", type=float, default=d_train.weight_decay)
    p.add_argument("--grad-clip", type=float, default=d_train.grad_clip)
    p.add_argument("--device", default=d_train.device, choices=("auto", "cpu", "cuda"))
    p.add_argument("--seed", type=int, default=d_train.seed)
    p.add_argument("--output-dir", type=Path, default=d_train.output_dir)

    a = p.parse_args(argv)
    data_cfg = DataConfig(
        inputs=a.inputs,
        input_dir=a.input_dir,
        pattern=a.pattern,
        operating_mode=a.operating_mode,
        seq_len=a.seq_len,
        stride=a.stride,
        train_ratio=a.train_ratio,
        batch_size=a.batch_size,
        seed=a.seed,
    )
    return TrainConfig(
        data=data_cfg,
        output_dir=a.output_dir,
        hidden_dim=a.hidden_dim,
        latent_dim=a.latent_dim,
        num_layers=a.num_layers,
        dropout=a.dropout,
        epochs=a.epochs,
        lr=a.lr,
        weight_decay=a.weight_decay,
        grad_clip=a.grad_clip,
        device=a.device,
        seed=a.seed,
    )


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(levelname)s %(message)s")
    train_baseline(parse_args())
