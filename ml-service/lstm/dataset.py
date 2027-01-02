"""Task I6 Phase 1: Normal-only CIRA 1 Hz sequence dataset and DataLoader builder.

Enforces:
  1. Normal-only CIRA recordings (complete == 1, startup_spike == 0; rejects synthetic fault data).
  2. Core 8 numeric sensor columns only (excludes Timestamp, ambient Barometer/Temperature, flags).
  3. Explicit zero-NaN / zero-Inf assertion prior to windowing and scaling.
  4. Operating-mode filter: 'all' vs 'running_only' (is_running == 1).
  5. Per-file chronological train/val split before windowing (prevents cross-day temperature drift
     imbalance and eliminates overlapping-window boundary leakage).
  6. Contiguous 1-second segment slicing (Timestamp.diff() == 1 s) so no window spans a time gap.
  7. StandardScaler fit strictly on the training split only.
"""
from __future__ import annotations

import logging
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np
import pandas as pd
import torch
from numpy.lib.stride_tricks import sliding_window_view
from sklearn.preprocessing import StandardScaler
from torch.utils.data import DataLoader, Dataset

log = logging.getLogger("i6.dataset")

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_DATA_DIR = REPO_ROOT / "data"
CLEANED_DATA_DIR = REPO_ROOT / "data" / "cleaned"

TIMESTAMP_COL = "Timestamp"
RUNNING_COL = "is_running"
COMPLETE_COL = "complete"
SPIKE_COL = "startup_spike"
FLAG_COLS = (RUNNING_COL, SPIKE_COL, COMPLETE_COL)
AMBIENT_COLS = ("Barometer", "Temperature")
SIMULATOR_GUARD_COLS = ("label", "anomaly_type", "source")

EXPECTED_CORE_COUNT = 8
SAMPLING_PERIOD_S = 1
OPERATING_MODES = ("all", "running_only")


@dataclass
class DataConfig:
    inputs: list[Path] = field(default_factory=list)
    input_dir: Path = DEFAULT_DATA_DIR
    pattern: str = "A_*_normal.csv"
    operating_mode: str = "all"     # "all" or "running_only"
    seq_len: int = 30               # 30 samples = 30 s at 1 Hz
    stride: int = 5                 # sliding step in samples (seconds) within contiguous segments
    train_ratio: float = 0.8        # chronological split per file (first 80% train, last 20% val)
    batch_size: int = 64
    num_workers: int = 0
    seed: int = 42

    def validate(self) -> None:
        if self.operating_mode not in OPERATING_MODES:
            raise ValueError(f"operating_mode must be one of {OPERATING_MODES}")
        if self.seq_len < 2:
            raise ValueError("seq_len must be >= 2")
        if not 1 <= self.stride <= self.seq_len:
            raise ValueError("stride must satisfy 1 <= stride <= seq_len")
        if not 0.5 <= self.train_ratio < 1.0:
            raise ValueError("train_ratio must satisfy 0.5 <= train_ratio < 1.0")
        if self.batch_size < 1:
            raise ValueError("batch_size must be >= 1")

    def resolve_input_files(self) -> list[Path]:
        if self.inputs:
            files = [Path(p) for p in self.inputs]
            missing = [str(p) for p in files if not p.exists()]
            if missing:
                raise FileNotFoundError(f"Training files not found: {missing}")
            return files

        search_dirs = [self.input_dir]
        for fallback in (CLEANED_DATA_DIR, DEFAULT_DATA_DIR):
            if fallback not in search_dirs:
                search_dirs.append(fallback)

        patterns = [self.pattern]
        if self.operating_mode == "running_only" and self.pattern == "A_*_normal.csv":
            patterns.append("A_*_normal_running.csv")

        for pat in patterns:
            for d in search_dirs:
                if d.exists():
                    matched = sorted(d.glob(pat))
                    if matched:
                        return matched

        raise FileNotFoundError(
            f"No CIRA normal files matching {patterns} found in {[str(d) for d in search_dirs]}. "
            "Provide --inputs or --input-dir."
        )


class SequenceWindowDataset(Dataset):
    """PyTorch Dataset returning scaled normal windows of shape (seq_len, num_features)."""

    def __init__(self, windows: np.ndarray) -> None:
        if windows.ndim != 3:
            raise ValueError(f"Expected 3D array (N, seq_len, num_features), got shape {windows.shape}")
        if not np.isfinite(windows).all():
            raise ValueError("Non-finite values (NaN/Inf) detected in sequence windows")
        self.tensors = torch.as_tensor(windows, dtype=torch.float32)

    def __len__(self) -> int:
        return int(self.tensors.shape[0])

    def __getitem__(self, idx: int) -> torch.Tensor:
        return self.tensors[idx]


def detect_core_columns(df: pd.DataFrame) -> list[str]:
    """Select the 8 core numeric sensor columns, excluding Timestamp, ambient, and flags."""
    excluded = {TIMESTAMP_COL, *FLAG_COLS, *AMBIENT_COLS, *SIMULATOR_GUARD_COLS}
    cols = [c for c in df.columns if c not in excluded and pd.api.types.is_numeric_dtype(df[c])]
    if len(cols) != EXPECTED_CORE_COUNT:
        raise ValueError(
            f"Expected {EXPECTED_CORE_COUNT} core CIRA sensor columns, found {len(cols)}: {cols}"
        )
    return cols


def load_and_filter_normal_file(
    path: Path, operating_mode: str
) -> tuple[pd.DataFrame, list[str], dict]:
    """Load one CIRA normal CSV, guard against fault data, filter rows, and assert zero NaNs."""
    df = pd.read_csv(path)
    if TIMESTAMP_COL not in df.columns:
        raise ValueError(f"{path.name}: missing '{TIMESTAMP_COL}' column")

    if "source" in df.columns and (df["source"].astype(str).str.lower() == "sim").any():
        raise ValueError(f"{path.name}: simulator data rejected; Task I6 trains on normal CIRA data only")
    if "label" in df.columns and (df["label"] != 0).any():
        raise ValueError(f"{path.name}: non-zero fault labels detected; normal-only data required")

    df[TIMESTAMP_COL] = pd.to_datetime(df[TIMESTAMP_COL], utc=True)
    core_cols = detect_core_columns(df)

    counts: dict[str, int] = {"rows_loaded": int(len(df))}

    if COMPLETE_COL in df.columns:
        mask = df[COMPLETE_COL] == 1
        counts["rows_dropped_incomplete"] = int((~mask).sum())
        df = df[mask]
    else:
        counts["rows_dropped_incomplete"] = 0

    if SPIKE_COL in df.columns:
        mask = df[SPIKE_COL] == 0
        counts["rows_dropped_startup_spike"] = int((~mask).sum())
        df = df[mask]
    else:
        counts["rows_dropped_startup_spike"] = 0

    if operating_mode == "running_only":
        if RUNNING_COL not in df.columns:
            raise ValueError(f"{path.name}: operating_mode='running_only' requires '{RUNNING_COL}' column")
        mask = df[RUNNING_COL] == 1
        counts["rows_dropped_idle"] = int((~mask).sum())
        df = df[mask]
    else:
        counts["rows_dropped_idle"] = 0

    df = df.sort_values(TIMESTAMP_COL).drop_duplicates(TIMESTAMP_COL).reset_index(drop=True)
    counts["rows_after_filter"] = int(len(df))

    if df.empty:
        raise ValueError(f"{path.name}: zero rows remain after normal/{operating_mode} filtering")

    nan_count = int(df[core_cols].isna().sum().sum())
    if nan_count > 0:
        raise ValueError(f"{path.name}: found {nan_count} NaN values in core sensor columns")
    if not np.isfinite(df[core_cols].to_numpy(dtype=np.float64)).all():
        raise ValueError(f"{path.name}: found Inf values in core sensor columns")

    return df, core_cols, counts


def split_contiguous_1hz(ts: pd.Series) -> list[tuple[int, int]]:
    """Return [start, end) slices where consecutive timestamps are strictly 1 second apart."""
    if ts.empty:
        return []
    breaks = ts.diff() != pd.Timedelta(seconds=SAMPLING_PERIOD_S)
    seg_ids = breaks.cumsum().to_numpy()
    boundaries = np.flatnonzero(np.diff(seg_ids)) + 1
    starts = np.r_[0, boundaries]
    ends = np.r_[boundaries, len(ts)]
    return list(zip(starts.tolist(), ends.tolist()))


def slice_segment_windows(
    df: pd.DataFrame, core_cols: list[str], seq_len: int, stride: int
) -> tuple[np.ndarray, dict]:
    """Slice (N, seq_len, num_features) windows strictly inside contiguous 1 Hz segments."""
    segments = split_contiguous_1hz(df[TIMESTAMP_COL])
    values = df[core_cols].to_numpy(dtype=np.float64)
    num_features = len(core_cols)

    blocks: list[np.ndarray] = []
    short_segments = 0
    short_rows = 0

    for a, b in segments:
        n = b - a
        if n < seq_len:
            short_segments += 1
            short_rows += n
            continue
        # sliding_window_view on axis=0 produces shape (n - seq_len + 1, num_features, seq_len)
        win = sliding_window_view(values[a:b], window_shape=seq_len, axis=0)[::stride]
        win = np.swapaxes(win, 1, 2)  # -> (n_windows, seq_len, num_features)
        blocks.append(win)

    if blocks:
        all_windows = np.concatenate(blocks, axis=0)
    else:
        all_windows = np.empty((0, seq_len, num_features), dtype=np.float64)

    info = {
        "rows": int(len(df)),
        "segments_total": len(segments),
        "segments_used": len(segments) - short_segments,
        "segments_dropped_short": short_segments,
        "rows_in_dropped_segments": short_rows,
        "windows": int(all_windows.shape[0]),
    }
    return all_windows, info


@dataclass
class PreparedData:
    train_loader: DataLoader
    val_loader: DataLoader
    scaler: StandardScaler
    feature_columns: list[str]
    train_shape: tuple[int, int, int]
    val_shape: tuple[int, int, int]
    split_summary: dict


def build_dataloaders(cfg: DataConfig) -> PreparedData:
    """Build chronological per-file train/val DataLoaders and train-only StandardScaler."""
    cfg.validate()
    files = cfg.resolve_input_files()

    train_blocks: list[np.ndarray] = []
    val_blocks: list[np.ndarray] = []
    train_raw_for_scaler: list[np.ndarray] = []
    per_file_summary: list[dict] = []
    feature_cols: list[str] | None = None

    for path in files:
        df, cols, filter_counts = load_and_filter_normal_file(path, cfg.operating_mode)
        if feature_cols is None:
            feature_cols = cols
        elif cols != feature_cols:
            raise ValueError(f"{path.name}: core columns {cols} do not match {feature_cols}")

        # Chronological split within each file BEFORE windowing: zero shared timestamps
        split_idx = int(len(df) * cfg.train_ratio)
        train_df = df.iloc[:split_idx].reset_index(drop=True)
        val_df = df.iloc[split_idx:].reset_index(drop=True)

        train_win, train_info = slice_segment_windows(train_df, cols, cfg.seq_len, cfg.stride)
        val_win, val_info = slice_segment_windows(val_df, cols, cfg.seq_len, cfg.stride)

        if train_win.shape[0] > 0:
            train_blocks.append(train_win)
            train_raw_for_scaler.append(train_df[cols].to_numpy(dtype=np.float64))
        if val_win.shape[0] > 0:
            val_blocks.append(val_win)

        file_meta = {
            "file": path.name,
            **filter_counts,
            "train_split": train_info,
            "val_split": val_info,
        }
        per_file_summary.append(file_meta)
        log.info(
            "%s (%s): %d valid rows -> train=%d windows (%d segs), val=%d windows (%d segs)",
            path.name,
            cfg.operating_mode,
            filter_counts["rows_after_filter"],
            train_info["windows"],
            train_info["segments_used"],
            val_info["windows"],
            val_info["segments_used"],
        )

    assert feature_cols is not None
    if not train_blocks or not val_blocks:
        raise ValueError(
            f"Insufficient windows after splitting (train_blocks={len(train_blocks)}, "
            f"val_blocks={len(val_blocks)}). Try a smaller --seq-len or --stride."
        )

    raw_train_windows = np.concatenate(train_blocks, axis=0)
    raw_val_windows = np.concatenate(val_blocks, axis=0)
    num_features = len(feature_cols)

    # Fit StandardScaler STRICTLY on chronological training rows only (no validation leakage)
    scaler = StandardScaler()
    scaler.fit(np.concatenate(train_raw_for_scaler, axis=0))

    scaled_train = scaler.transform(raw_train_windows.reshape(-1, num_features)).reshape(raw_train_windows.shape)
    scaled_val = scaler.transform(raw_val_windows.reshape(-1, num_features)).reshape(raw_val_windows.shape)

    assert not np.isnan(scaled_train).any(), "NaN found in scaled_train"
    assert not np.isnan(scaled_val).any(), "NaN found in scaled_val"

    train_ds = SequenceWindowDataset(scaled_train)
    val_ds = SequenceWindowDataset(scaled_val)

    gen = torch.Generator()
    gen.manual_seed(cfg.seed)

    train_loader = DataLoader(
        train_ds,
        batch_size=cfg.batch_size,
        shuffle=True,
        num_workers=cfg.num_workers,
        generator=gen,
    )
    val_loader = DataLoader(
        val_ds,
        batch_size=cfg.batch_size,
        shuffle=False,
        num_workers=cfg.num_workers,
    )

    summary = {
        "files_loaded": [p.name for p in files],
        "operating_mode": cfg.operating_mode,
        "train_ratio_per_file": cfg.train_ratio,
        "scaler_fit_scope": "chronological train split rows only",
        "total_train_windows": int(scaled_train.shape[0]),
        "total_val_windows": int(scaled_val.shape[0]),
        "per_file": per_file_summary,
    }
    return PreparedData(
        train_loader=train_loader,
        val_loader=val_loader,
        scaler=scaler,
        feature_columns=feature_cols,
        train_shape=(int(scaled_train.shape[0]), cfg.seq_len, num_features),
        val_shape=(int(scaled_val.shape[0]), cfg.seq_len, num_features),
        split_summary=summary,
    )
