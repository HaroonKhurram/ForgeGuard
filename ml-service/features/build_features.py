"""I4: sliding-window feature engineering for cleaned CIRA pump telemetry.

Pipeline per input CSV:
    load -> filter valid rows -> split into contiguous 1 Hz segments
         -> slide fixed-size windows inside each segment (drop incomplete edge windows)
         -> compute mean, std, min, max, and RMS per core sensor column

Windows never span a timestamp jump > 1 second.
Scope boundary: feature engineering only (no anomaly detectors or LSTM logic).
"""
from __future__ import annotations

import argparse
import json
import logging
import platform
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
import pandas as pd
from numpy.lib.stride_tricks import sliding_window_view

try:
    from . import config as C
except ImportError:
    import config as C  # type: ignore[no-redef]

log = logging.getLogger("i4")


# --------------------------------------------------------------------------- load
def load_file(path: Path) -> pd.DataFrame:
    df = pd.read_csv(path)
    if C.TIMESTAMP_COL not in df.columns:
        raise ValueError(f"{path.name}: missing '{C.TIMESTAMP_COL}' column")
    df[C.TIMESTAMP_COL] = pd.to_datetime(df[C.TIMESTAMP_COL], utc=True)
    return df


def detect_feature_columns(df: pd.DataFrame, include_ambient: bool) -> list[str]:
    """Identify the 8 core numeric sensor columns, excluding timestamp, flags, and ambient."""
    excluded = {C.TIMESTAMP_COL, *C.FLAG_COLS, *C.AMBIENT_COLS}
    core = [c for c in df.columns if c not in excluded and pd.api.types.is_numeric_dtype(df[c])]
    if len(core) != C.EXPECTED_CORE_COUNT:
        log.warning("Expected %d core columns, found %d: %s", C.EXPECTED_CORE_COUNT, len(core), core)
    if include_ambient:
        core += [c for c in C.AMBIENT_COLS if c in df.columns and pd.api.types.is_numeric_dtype(df[c])]
    return core


def load_units(path: Path) -> dict[str, str]:
    if not path.exists():
        return {}
    d = pd.read_csv(path)
    return dict(zip(d["column"], d["unit"])) if {"column", "unit"} <= set(d.columns) else {}


def resolve_machine_id(path: Path, cfg: C.FeatureConfig) -> str:
    if cfg.machine_id:
        return cfg.machine_id
    prefix = path.name.split("_", 1)[0]
    return C.PUMP_TO_MACHINE.get(prefix, "pump1")


# ------------------------------------------------------------------- row filter
def filter_rows(df: pd.DataFrame, cols: list[str], cfg: C.FeatureConfig) -> tuple[pd.DataFrame, dict]:
    """Retain complete, non-NaN rows (and optionally is_running == 1). Dropped rows become gaps."""
    stats: dict[str, int] = {"rows_input": int(len(df))}

    if C.COMPLETE_COL in df.columns:
        keep = df[C.COMPLETE_COL] == 1
        stats["rows_removed_incomplete"] = int((~keep).sum())
        df = df[keep]
    else:
        stats["rows_removed_incomplete"] = 0

    if cfg.running_only:
        if C.RUNNING_COL not in df.columns:
            raise ValueError(f"running_only=True requires '{C.RUNNING_COL}' column")
        keep = df[C.RUNNING_COL] == 1
        stats["rows_removed_not_running"] = int((~keep).sum())
        df = df[keep]
    else:
        stats["rows_removed_not_running"] = 0

    keep = df[cols].notna().all(axis=1)
    stats["rows_removed_nan_in_feature_cols"] = int((~keep).sum())
    df = df[keep]

    before = len(df)
    df = df.sort_values(C.TIMESTAMP_COL).drop_duplicates(C.TIMESTAMP_COL)
    stats["rows_removed_duplicate_timestamp"] = int(before - len(df))
    stats["rows_valid"] = int(len(df))
    return df.reset_index(drop=True), stats


# --------------------------------------------------------------- segmentation
def split_segments(ts: pd.Series) -> list[tuple[int, int]]:
    """Return [start, end) index slices where consecutive timestamps satisfy diff == 1 s."""
    if ts.empty:
        return []
    breaks = ts.diff() != pd.Timedelta(seconds=C.SAMPLING_PERIOD_S)
    seg_id = breaks.cumsum().to_numpy()
    bounds = np.flatnonzero(np.diff(seg_id)) + 1
    starts = np.r_[0, bounds]
    ends = np.r_[bounds, len(ts)]
    return list(zip(starts.tolist(), ends.tolist()))


# -------------------------------------------------------------------- windows
def window_stats(values: np.ndarray, window: int, stride: int, ddof: int) -> dict[str, np.ndarray]:
    """Compute vectorized window metrics over (n_samples, n_cols) -> (n_windows, n_cols)."""
    v = sliding_window_view(values, window, axis=0)[::stride]   # shape: (n_windows, n_cols, window)
    return {
        "mean": v.mean(axis=2),
        "std": v.std(axis=2, ddof=ddof),
        "min": v.min(axis=2),
        "max": v.max(axis=2),
        "rms": np.sqrt(np.mean(np.square(v), axis=2)),
    }


def process_file(path: Path, cfg: C.FeatureConfig) -> tuple[pd.DataFrame, dict, list[str]]:
    raw = load_file(path)
    cols = detect_feature_columns(raw, cfg.include_ambient)
    df, row_stats = filter_rows(raw, cols, cfg)
    machine_id = resolve_machine_id(path, cfg)
    W, S = cfg.window_size, cfg.stride

    frames: list[pd.DataFrame] = []
    dropped_segments: list[dict] = []
    tail_rows_unused = 0
    incomplete_edge_windows = 0
    segments = split_segments(df[C.TIMESTAMP_COL])

    for seg_no, (a, b) in enumerate(segments):
        n = b - a
        ts = df[C.TIMESTAMP_COL].iloc[a:b]
        candidate_strides = (n - 1) // S + 1

        if n < W:
            incomplete_edge_windows += candidate_strides
            dropped_segments.append({
                "segment_id": seg_no,
                "start": ts.iloc[0].isoformat(),
                "end": ts.iloc[-1].isoformat(),
                "n_rows": int(n),
            })
            continue

        stats = window_stats(df[cols].iloc[a:b].to_numpy(dtype=float), W, S, cfg.std_ddof)
        n_win = stats["mean"].shape[0]
        starts = np.arange(n_win) * S
        incomplete_edge_windows += int(candidate_strides - n_win)
        tail_rows_unused += int(n - (starts[-1] + W))

        has_running = C.RUNNING_COL in df.columns
        if has_running:
            running = df[C.RUNNING_COL].iloc[a:b].to_numpy(dtype=float)
            ratio = np.nanmean(sliding_window_view(running, W)[::S], axis=1)
        else:
            ratio = np.full(n_win, np.nan)

        out = pd.DataFrame({
            "machine_id": machine_id,
            "source_file": path.name,
            "segment_id": seg_no,
            "window_start": ts.iloc[starts].to_numpy(),
            "window_end": ts.iloc[starts + W - 1].to_numpy(),
            "n_samples": W,
            "running_ratio": np.round(ratio, 4),
            "running_mode": np.where(np.isnan(ratio), -1, (ratio >= 0.5).astype(int)),
        })

        feature_dict = {
            f"{col}__{stat}": stats[stat][:, j]
            for stat in C.STATS
            for j, col in enumerate(cols)
        }
        out = pd.concat([out, pd.DataFrame(feature_dict)], axis=1)
        frames.append(out)

    features = pd.concat(frames, ignore_index=True) if frames else pd.DataFrame()
    meta = {
        "source_file": path.name,
        "machine_id": machine_id,
        **row_stats,
        "segments_total": len(segments),
        "segments_used": len(segments) - len(dropped_segments),
        "segments_dropped_shorter_than_window": len(dropped_segments),
        "incomplete_edge_windows_dropped": incomplete_edge_windows,
        "rows_in_dropped_segments": int(sum(d["n_rows"] for d in dropped_segments)),
        "rows_unused_in_segment_tails": tail_rows_unused,
        "windows_produced": int(len(features)),
        "dropped_segments": dropped_segments,
    }
    log.info(
        "%s: %d valid rows -> %d segments (%d short segments dropped, %d incomplete edge windows dropped, "
        "%d tail rows unused) -> %d full windows",
        path.name,
        row_stats["rows_valid"],
        len(segments),
        len(dropped_segments),
        incomplete_edge_windows,
        tail_rows_unused,
        len(features),
    )
    return features, meta, cols


# --------------------------------------------------------------------- output
def save_outputs(features: pd.DataFrame, meta: dict, cfg: C.FeatureConfig) -> tuple[Path, Path]:
    cfg.output_dir.mkdir(parents=True, exist_ok=True)
    tag = f"w{cfg.window_size}_s{cfg.stride}" + ("_running" if cfg.running_only else "_all")
    data_path = cfg.output_dir / f"i4_features_{tag}.{cfg.output_format}"
    if cfg.output_format == "parquet":
        features.to_parquet(data_path, index=False)
    else:
        features.to_csv(data_path, index=False, date_format="%Y-%m-%dT%H:%M:%SZ")
    meta["output_file"] = data_path.name
    meta_path = cfg.output_dir / f"i4_features_{tag}_metadata.json"
    meta_path.write_text(json.dumps(meta, indent=2, default=str), encoding="utf-8")
    log.info("Saved features to %s (%d windows) and metadata to %s", data_path, len(features), meta_path)
    return data_path, meta_path


def run(cfg: C.FeatureConfig) -> pd.DataFrame:
    cfg.validate()
    files = cfg.input_files()
    units = load_units(cfg.resolve_column_dictionary())

    all_feats: list[pd.DataFrame] = []
    per_file: list[dict] = []
    feature_cols: list[str] | None = None

    for path in files:
        feats, meta, cols = process_file(path, cfg)
        if feature_cols is None:
            feature_cols = cols
        elif cols != feature_cols:
            raise ValueError(f"{path.name}: detected columns {cols} differ from {feature_cols}")
        all_feats.append(feats)
        per_file.append(meta)

    assert feature_cols is not None
    non_empty = [f for f in all_feats if not f.empty]
    id_columns = [
        "machine_id", "source_file", "segment_id", "window_start",
        "window_end", "n_samples", "running_ratio", "running_mode",
    ]
    engineered_cols = [f"{c}__{s}" for s in C.STATS for c in feature_cols]
    features = (
        pd.concat(non_empty, ignore_index=True)
        if non_empty
        else pd.DataFrame(columns=id_columns + engineered_cols)
    )

    meta = {
        "task": "I4 — Window Feature Engineering",
        "created_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "sampling_assumption": f"regular {C.SAMPLING_PERIOD_S} s (1 Hz) UTC timestamp grid from Task I3",
        "window_size_samples": cfg.window_size,
        "window_size_seconds": cfg.window_size * C.SAMPLING_PERIOD_S,
        "stride_samples": cfg.stride,
        "stride_seconds": cfg.stride * C.SAMPLING_PERIOD_S,
        "row_filter": {
            "complete_eq_1": True,
            "running_only": cfg.running_only,
            "include_ambient": cfg.include_ambient,
            "nan_in_feature_columns": "dropped prior to 1 Hz segmentation (creates segment break)",
        },
        "segmentation_policy": "split into contiguous 1 Hz blocks wherever Timestamp.diff() != 1 s; windows never cross gaps",
        "incomplete_window_policy": (
            "drop incomplete edge windows: segments with length < window_size and trailing stride starts "
            "with fewer than window_size samples are discarded and logged"
        ),
        "std_ddof": cfg.std_ddof,
        "rms_formula": "sqrt((1/N) * sum(x_i^2))",
        "window_end_semantics": "inclusive timestamp of the final sample in the window (window_start + (W - 1) s)",
        "operating_state_summary": "running_ratio = mean(is_running) over window; running_mode = 1 if running_ratio >= 0.5 else 0",
        "machine_id_mapping": cfg.machine_id if cfg.machine_id else C.PUMP_TO_MACHINE,
        "sensor_columns": [{"column": c, "unit": units.get(c, "")} for c in feature_cols],
        "statistics": list(C.STATS),
        "id_columns": id_columns,
        "feature_columns": engineered_cols,
        "n_feature_columns": len(engineered_cols),
        "totals": {
            "files_processed": len(files),
            "windows_produced": int(len(features)),
            "segments_dropped_shorter_than_window": int(sum(m["segments_dropped_shorter_than_window"] for m in per_file)),
            "incomplete_edge_windows_dropped": int(sum(m["incomplete_edge_windows_dropped"] for m in per_file)),
            "rows_in_dropped_segments": int(sum(m["rows_in_dropped_segments"] for m in per_file)),
            "rows_unused_in_segment_tails": int(sum(m["rows_unused_in_segment_tails"] for m in per_file)),
        },
        "per_file": per_file,
        "software": {
            "python": platform.python_version(),
            "pandas": pd.__version__,
            "numpy": np.__version__,
        },
    }
    save_outputs(features, meta, cfg)
    return features


# ------------------------------------------------------------------------ CLI
def parse_args(argv: list[str] | None = None) -> C.FeatureConfig:
    d = C.FeatureConfig()
    p = argparse.ArgumentParser(description="ForgeGuard Task I4: sliding-window feature engineering")
    p.add_argument("--input-dir", type=Path, default=d.input_dir, help="directory containing cleaned CIRA CSVs")
    p.add_argument("--pattern", default=d.pattern, help="glob pattern inside --input-dir (default: A_*_normal.csv)")
    p.add_argument("--inputs", type=Path, nargs="+", default=[], help="explicit input CSV path(s); overrides --pattern")
    p.add_argument("--column-dictionary", type=Path, default=d.column_dictionary, help="path to column_dictionary.csv")
    p.add_argument("--output-dir", type=Path, default=d.output_dir, help="output folder for engineered features + JSON")
    p.add_argument("--window-size", type=int, default=d.window_size, help="window length in seconds at 1 Hz (default: 30)")
    p.add_argument("--stride", type=int, default=d.stride, help="sliding step in seconds at 1 Hz (default: 10)")
    p.add_argument("--running-only", action="store_true", help="keep only is_running == 1 rows before segmentation")
    p.add_argument("--include-ambient", action="store_true", help="include Barometer and Temperature columns")
    p.add_argument("--machine-id", default=None, help="override ForgeGuard machine_id (default: A -> pump1)")
    p.add_argument("--ddof", type=int, default=d.std_ddof, choices=(0, 1), help="std degrees of freedom (default: 0)")
    p.add_argument("--format", dest="output_format", default=d.output_format, choices=("csv", "parquet"))
    a = p.parse_args(argv)
    return C.FeatureConfig(
        input_dir=a.input_dir,
        pattern=a.pattern,
        inputs=a.inputs,
        column_dictionary=a.column_dictionary,
        output_dir=a.output_dir,
        window_size=a.window_size,
        stride=a.stride,
        running_only=a.running_only,
        include_ambient=a.include_ambient,
        machine_id=a.machine_id,
        std_ddof=a.ddof,
        output_format=a.output_format,
    )


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(levelname)s %(message)s")
    run(parse_args())
