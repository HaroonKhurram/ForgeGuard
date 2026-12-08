"""I4 configuration: window feature engineering for cleaned CIRA pump data.

All tunable settings live here so every feature run is reproducible and its
JSON metadata records the exact parameters used.
"""
from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_CLEANED_DIR = REPO_ROOT / "data" / "cleaned"
FALLBACK_DATA_DIR = REPO_ROOT / "data"

# ---- Column roles (names from data/cleaned/column_dictionary.csv, Task I3) ----
TIMESTAMP_COL = "Timestamp"
RUNNING_COL = "is_running"
COMPLETE_COL = "complete"
FLAG_COLS = ("is_running", "startup_spike", "complete")
AMBIENT_COLS = ("Barometer", "Temperature")      # up to ~11% NaN on June 11; excluded by default
EXPECTED_CORE_COUNT = 8                          # 8 core sensor columns guaranteed when complete == 1

# ---- Sampling grid (Task I3 placed all recordings on a regular 1 Hz UTC grid) ----
SAMPLING_PERIOD_S = 1

# ---- Window statistics computed per core sensor column ----
STATS = ("mean", "std", "min", "max", "rms")

# ---- CIRA pump letter -> ForgeGuard machine ID (configurable pending M1 sign-off) ----
PUMP_TO_MACHINE = {"A": "pump1"}


@dataclass
class FeatureConfig:
    input_dir: Path = DEFAULT_CLEANED_DIR
    pattern: str = "A_*_normal.csv"
    inputs: list[Path] = field(default_factory=list)   # explicit paths override input_dir + pattern
    column_dictionary: Path = DEFAULT_CLEANED_DIR / "column_dictionary.csv"
    output_dir: Path = REPO_ROOT / "ml-service" / "features" / "output"
    window_size: int = 30           # samples = seconds at 1 Hz
    stride: int = 10                # samples = seconds at 1 Hz
    running_only: bool = False      # True -> filter to is_running == 1 before segmentation
    include_ambient: bool = False   # True -> include Barometer and Temperature in feature cols
    machine_id: str | None = None   # None -> derive from filename prefix via PUMP_TO_MACHINE
    std_ddof: int = 0               # 0 = population std (consistent with 1/N in RMS)
    output_format: str = "csv"      # "csv" or "parquet"

    def validate(self) -> None:
        if self.window_size < 2:
            raise ValueError("window_size must be >= 2 samples")
        if not 1 <= self.stride <= self.window_size:
            raise ValueError("stride must be between 1 and window_size")
        if self.std_ddof not in (0, 1):
            raise ValueError("std_ddof must be 0 or 1")
        if self.output_format not in ("csv", "parquet"):
            raise ValueError("output_format must be 'csv' or 'parquet'")

    def resolve_column_dictionary(self) -> Path:
        if self.column_dictionary.exists():
            return self.column_dictionary
        alt = FALLBACK_DATA_DIR / "column_dictionary.csv"
        return alt if alt.exists() else self.column_dictionary

    def input_files(self) -> list[Path]:
        if self.inputs:
            files = [Path(p) for p in self.inputs]
            missing = [str(p) for p in files if not p.exists()]
            if missing:
                raise FileNotFoundError(f"Input files not found: {missing}")
            return files

        search_dirs = [self.input_dir]
        if self.input_dir == DEFAULT_CLEANED_DIR and FALLBACK_DATA_DIR not in search_dirs:
            search_dirs.append(FALLBACK_DATA_DIR)

        for d in search_dirs:
            if d.exists():
                files = sorted(d.glob(self.pattern))
                if files:
                    return files

        raise FileNotFoundError(
            f"No files match {self.pattern!r} in {[str(d) for d in search_dirs]}. "
            "Pass --inputs / --input-dir, or --pattern 'A_*_normal_running.csv' for committed running subsets."
        )
