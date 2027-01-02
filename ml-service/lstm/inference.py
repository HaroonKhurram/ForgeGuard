"""Task I6 (Remaining 5%, Milestone 3): FastAPI (I8) Inference Adapter & Latency Benchmark.

Provides `LSTMAnomalyScorer`, a lightweight, stateful inference loader that loads
`lstm_ae_best.pt`, `scaler.joblib`, and `model_meta.json` once at service startup and
scores incoming telemetry windows via `score_window(window_rows_or_payload) -> dict`.

Scope boundary: Does NOT define FastAPI routes (owned by Fatima, Task I8).
"""
from __future__ import annotations

import argparse
import json
import logging
import math
import time
from collections.abc import Mapping, Sequence
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import joblib
import numpy as np
import torch

try:
    from .dataset import REPO_ROOT
    from .model import LSTMAutoencoder
    from .train import resolve_device
except ImportError:
    from dataset import REPO_ROOT  # type: ignore[no-redef]
    from model import LSTMAutoencoder  # type: ignore[no-redef]
    from train import resolve_device  # type: ignore[no-redef]

log = logging.getLogger("i6.inference")


class LSTMAnomalyScorer:
    """Thread-safe read-only PyTorch inference wrapper for FastAPI POST /score (Task I8)."""

    def __init__(
        self,
        artifacts_dir: Path | str = REPO_ROOT / "ml-service" / "lstm" / "artifacts",
        device: str = "cpu",
    ) -> None:
        self.artifacts_dir = Path(artifacts_dir)
        self.meta_path = self.artifacts_dir / "model_meta.json"
        self.weights_path = self.artifacts_dir / "lstm_ae_best.pt"
        self.scaler_path = self.artifacts_dir / "scaler.joblib"

        for required in (self.meta_path, self.weights_path, self.scaler_path):
            if not required.exists():
                raise FileNotFoundError(f"Required inference artifact not found: {required}")

        self.meta: dict[str, Any] = json.loads(self.meta_path.read_text(encoding="utf-8"))
        if self.meta.get("threshold") is None:
            raise ValueError(
                f"{self.meta_path} has threshold=null. Run calibrate.py before initializing LSTMAnomalyScorer."
            )

        self.threshold = float(self.meta["threshold"])
        if not math.isfinite(self.threshold) or self.threshold <= 0.0:
            raise ValueError(f"Invalid calibrated threshold in {self.meta_path}: {self.threshold}")

        self.model_version = str(self.meta["model_version"])
        self.feature_columns: list[str] = list(self.meta["feature_columns"])
        self.seq_len = int(self.meta["seq_len"])
        self.num_features = int(self.meta["num_features"])
        self.error_metric = str(self.meta.get("error_metric", "mse")).lower()

        self.device = resolve_device(device)
        self.scaler = joblib.load(self.scaler_path)
        ckpt = torch.load(self.weights_path, map_location=self.device, weights_only=False)

        arch = ckpt["architecture"]
        if int(arch["seq_len"]) != self.seq_len or int(arch["num_features"]) != self.num_features:
            raise ValueError("Mismatch between model_meta.json and lstm_ae_best.pt architecture")
        if int(self.scaler.n_features_in_) != self.num_features:
            raise ValueError(
                f"Scaler expects {self.scaler.n_features_in_} features, model expects {self.num_features}"
            )
        if len(self.feature_columns) != self.num_features:
            raise ValueError("feature_columns length does not match num_features")

        self.model = LSTMAutoencoder(**arch).to(self.device)
        self.model.load_state_dict(ckpt["model_state_dict"])
        self.model.eval()
        for param in self.model.parameters():
            param.requires_grad_(False)

    def _extract_matrix(self, window_input: Mapping[str, Any] | Sequence[Mapping[str, Any]]) -> np.ndarray:
        """Parse either {'device_id': ..., 'window': [...]} or [...] into (seq_len, num_features)."""
        if isinstance(window_input, Mapping):
            if "window" not in window_input:
                raise ValueError("Input mapping must contain a 'window' list of timestamped readings")
            rows = window_input["window"]
        else:
            rows = window_input

        if not isinstance(rows, Sequence) or len(rows) != self.seq_len:
            actual = len(rows) if isinstance(rows, Sequence) else type(rows).__name__
            raise ValueError(f"Expected window of exact length seq_len={self.seq_len}, got {actual}")

        matrix = np.empty((self.seq_len, self.num_features), dtype=np.float64)
        for i, row in enumerate(rows):
            for j, col in enumerate(self.feature_columns):
                if col not in row:
                    raise KeyError(
                        f"Window row {i} missing required sensor field '{col}'. "
                        f"Expected fields: {self.feature_columns}"
                    )
                val = row[col]
                if val is None:
                    raise ValueError(f"Window row {i} field '{col}' is None")
                matrix[i, j] = float(val)

        if not np.isfinite(matrix).all():
            raise ValueError("Window contains NaN or Inf sensor values")
        return matrix

    def score_window(
        self, window_rows: Mapping[str, Any] | Sequence[Mapping[str, Any]]
    ) -> dict[str, float | bool | str]:
        """Score one contiguous sensor window and return the POST /score response contract."""
        raw_matrix = self._extract_matrix(window_rows)
        scaled = self.scaler.transform(raw_matrix)
        x = torch.as_tensor(scaled, dtype=torch.float32, device=self.device).unsqueeze(0)

        with torch.inference_mode():
            x_hat = self.model(x)
            diff = x_hat - x
            if self.error_metric == "mae":
                err = float(torch.mean(torch.abs(diff)).item())
            else:
                err = float(torch.mean(diff * diff).item())

        return {
            "score": round(err, 6),
            "is_anomaly": bool(err > self.threshold),
            "model_version": self.model_version,
        }


def make_synthetic_payload(scorer: LSTMAnomalyScorer, device_id: str = "pump1") -> dict[str, Any]:
    """Construct a valid contract payload around the fitted training mean for smoke/latency tests."""
    means = scorer.scaler.mean_
    window = []
    for t in range(scorer.seq_len):
        row: dict[str, Any] = {"time": f"2026-12-09T10:00:{t % 60:02d}Z"}
        for j, col in enumerate(scorer.feature_columns):
            row[col] = round(float(means[j]), 5)
        window.append(row)
    return {"device_id": device_id, "window": window}


def verify_and_benchmark(
    artifacts_dir: Path,
    iterations: int = 500,
    warmup: int = 30,
    device: str = "cpu",
) -> dict[str, Any]:
    """Verify full artifact reload, contract output schema, and single-window CPU latency."""
    t_load_start = time.perf_counter()
    scorer = LSTMAnomalyScorer(artifacts_dir=artifacts_dir, device=device)
    startup_load_ms = (time.perf_counter() - t_load_start) * 1000.0

    payload = make_synthetic_payload(scorer)
    sample_output = scorer.score_window(payload)

    assert set(sample_output.keys()) == {"score", "is_anomaly", "model_version"}
    assert isinstance(sample_output["score"], float)
    assert isinstance(sample_output["is_anomaly"], bool)
    assert isinstance(sample_output["model_version"], str)

    for _ in range(warmup):
        scorer.score_window(payload)

    timings_ms = np.empty(iterations, dtype=np.float64)
    for i in range(iterations):
        t0 = time.perf_counter()
        scorer.score_window(payload)
        timings_ms[i] = (time.perf_counter() - t0) * 1000.0

    report = {
        "task": "I6 — Artifact Reload Verification & Single-Window CPU Latency Micro-Benchmark",
        "timestamp_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "device": str(scorer.device),
        "model_version": scorer.model_version,
        "seq_len": scorer.seq_len,
        "num_features": scorer.num_features,
        "feature_columns": scorer.feature_columns,
        "calibrated_threshold": scorer.threshold,
        "error_metric": scorer.error_metric,
        "startup_load_ms": round(startup_load_ms, 3),
        "smoke_test_output": sample_output,
        "benchmark_iterations": iterations,
        "warmup_iterations": warmup,
        "latency_ms": {
            "mean": round(float(np.mean(timings_ms)), 4),
            "std": round(float(np.std(timings_ms)), 4),
            "min": round(float(np.min(timings_ms)), 4),
            "p50_median": round(float(np.percentile(timings_ms, 50)), 4),
            "p95": round(float(np.percentile(timings_ms, 95)), 4),
            "p99": round(float(np.percentile(timings_ms, 99)), 4),
            "max": round(float(np.max(timings_ms)), 4),
        },
    }
    bench_path = artifacts_dir / "latency_benchmark.json"
    bench_path.write_text(json.dumps(report, indent=2), encoding="utf-8")

    log.info(
        "Reload OK (%s, T=%d, F=%d, threshold=%.6f) | sample=%s | CPU latency (%d runs): "
        "median=%.3f ms, p95=%.3f ms, p99=%.3f ms -> %s",
        scorer.model_version,
        scorer.seq_len,
        scorer.num_features,
        scorer.threshold,
        sample_output,
        iterations,
        report["latency_ms"]["p50_median"],
        report["latency_ms"]["p95"],
        report["latency_ms"]["p99"],
        bench_path,
    )
    return report


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Verify I6 LSTM artifacts and benchmark CPU scoring latency")
    p.add_argument("--artifacts-dir", type=Path, default=REPO_ROOT / "ml-service" / "lstm" / "artifacts")
    p.add_argument("--iterations", type=int, default=500)
    p.add_argument("--warmup", type=int, default=30)
    p.add_argument("--device", default="cpu", choices=("auto", "cpu", "cuda"))
    return p.parse_args(argv)


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(levelname)s %(message)s")
    args = parse_args()
    verify_and_benchmark(
        artifacts_dir=args.artifacts_dir,
        iterations=args.iterations,
        warmup=args.warmup,
        device=args.device,
    )
