import os
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import torch
from fastapi import FastAPI, HTTPException
from pydantic import BaseModel, Field
from sklearn.ensemble import IsolationForest

from lstm.inference import LSTMAnomalyScorer

# I8: inference service. Default backend is I6 LSTM Autoencoder (lstm-ae-v1).
# Set MODEL_BACKEND=iforest to explicitly fall back to IsolationForest.
SIM = Path(__file__).resolve().parents[1] / "simulator" / "output" / "simulated_readings.csv"
ARTIFACTS_DIR = Path(__file__).resolve().parent / "lstm" / "artifacts"
MODEL_BACKEND = os.getenv("MODEL_BACKEND", "lstm").strip().lower()
IFOREST_WINDOW = 60

app = FastAPI(title="ForgeGuard ML service")


def window_features(vib, temp):
    """4 numbers describing one window: mean and std of vibration and temp."""
    return [np.mean(vib), np.std(vib), np.mean(temp), np.std(temp)]


def train_iforest():
    df = pd.read_csv(SIM)
    df = df[(df["is_running"] == 1) & (df["label"] == 0)].dropna(subset=["vibration", "temp"])
    rows = []
    for _, g in df.groupby("device_id"):
        for i in range(0, len(g) - IFOREST_WINDOW + 1, IFOREST_WINDOW):
            w = g.iloc[i:i + IFOREST_WINDOW]
            rows.append(window_features(w["vibration"], w["temp"]))
    model = IsolationForest(n_estimators=100, contamination=0.01, random_state=42)
    model.fit(np.array(rows))
    return model


if MODEL_BACKEND == "iforest":
    _iforest_model = train_iforest()
    _lstm_scorer = None
    _observed_indices: list[int] = []
    ACTIVE_VERSION = "iforest-v1"
    WINDOW_SIZE = IFOREST_WINDOW
elif MODEL_BACKEND == "lstm":
    _lstm_scorer = LSTMAnomalyScorer(artifacts_dir=ARTIFACTS_DIR, device="cpu")
    _iforest_model = None
    _observed_indices = [
        _lstm_scorer.feature_columns.index(col)
        for col in ("A_ACR_Pmp.SV", "A_Temp.PV")
        if col in _lstm_scorer.feature_columns
    ]
    ACTIVE_VERSION = _lstm_scorer.model_version
    WINDOW_SIZE = _lstm_scorer.seq_len
else:
    raise ValueError(f"Unsupported MODEL_BACKEND '{MODEL_BACKEND}'. Use 'lstm' or 'iforest'.")


class Reading(BaseModel):
    time: str
    vibration: float
    temp: float


class ScoreRequest(BaseModel):
    device_id: str
    window: list[Reading] = Field(min_length=1)


class ScoreResponse(BaseModel):
    score: float
    is_anomaly: bool
    model_version: str
    anomaly_type: str | None = None


def classify_anomaly_type(readings: list[Reading]) -> str:
    """Classify an anomalous window into one of the 4 ForgeGuard anomaly types (I1b/I7)."""
    vib = np.array([r.vibration for r in readings], dtype=np.float64)
    temp = np.array([r.temp for r in readings], dtype=np.float64)

    vib_med = float(np.median(vib))
    vib_dev = np.abs(vib - vib_med)
    spike_count = int(np.sum(vib_dev > 10.0))

    # 1. Point Spike: isolated 1-4 sample excursion far from the window median
    if 1 <= spike_count <= 4 or (float(np.max(vib_dev)) > 12.0 and spike_count <= 6):
        return "Point Spike"

    # 2. Collective: sustained ramp or elevated level across the window
    q = max(1, len(vib) // 4)
    ramp = float(np.mean(vib[-q:]) - np.mean(vib[:q]))
    if float(np.mean(vib)) > 41.5 or float(np.mean(temp)) > 41.0 or ramp > 3.5:
        return "Collective"

    # 3. Contextual: operating-regime mismatch (e.g. idle vs running mismatch)
    if (float(np.mean(vib)) < 5.0 or float(np.mean(temp)) < 31.0) or (
        float(np.min(vib)) < 5.0 and float(np.max(vib)) > 20.0
    ):
        return "Contextual"

    # 4. Multivariate: values remain in normal individual bounds but joint correlation broke
    return "Multivariate"


def _to_cira_rows(readings: list[Reading], scorer: LSTMAnomalyScorer) -> list[dict[str, Any]]:
    """Map {time, vibration, temp} readings onto the 8-feature LSTM schema using training means for unmeasured channels."""
    means = scorer.scaler.mean_
    col_idx = {col: idx for idx, col in enumerate(scorer.feature_columns)}
    rows: list[dict[str, Any]] = []
    for r in readings:
        row: dict[str, Any] = {"time": r.time}
        for col, idx in col_idx.items():
            row[col] = float(means[idx])
        if "A_ACR_Pmp.SV" in row:
            row["A_ACR_Pmp.SV"] = float(r.vibration)
        if "A_Temp.PV" in row:
            row["A_Temp.PV"] = float(r.temp)
        rows.append(row)
    return rows


def _score_observed_channels(readings: list[Reading], scorer: LSTMAnomalyScorer) -> dict[str, float | bool | str]:
    """Score reconstruction error over the 2 observed MQTT channels so 6 mean-padded channels do not dilute faults."""
    cira_rows = _to_cira_rows(readings, scorer)
    if not _observed_indices:
        return scorer.score_window({"device_id": "unknown", "window": cira_rows})

    raw_matrix = scorer._extract_matrix(cira_rows)
    scaled = scorer.scaler.transform(raw_matrix)
    x = torch.as_tensor(scaled, dtype=torch.float32, device=scorer.device).unsqueeze(0)

    with torch.inference_mode():
        x_hat = scorer.model(x)
        diff = x_hat[:, :, _observed_indices] - x[:, :, _observed_indices]
        if scorer.error_metric == "mae":
            err = float(torch.mean(torch.abs(diff)).item())
        else:
            err = float(torch.mean(diff * diff).item())

    return {
        "score": round(err, 6),
        "is_anomaly": bool(err > scorer.threshold),
        "model_version": scorer.model_version,
    }


@app.get("/health")
def health():
    return {
        "status": "ok",
        "model_version": ACTIVE_VERSION,
        "model_backend": MODEL_BACKEND,
        "window_size": WINDOW_SIZE,
    }


@app.post("/score", response_model=ScoreResponse)
def score(req: ScoreRequest):
    if MODEL_BACKEND == "iforest":
        vib = [r.vibration for r in req.window]
        temp = [r.temp for r in req.window]
        x = np.array([window_features(vib, temp)])
        raw = -_iforest_model.score_samples(x)[0]
        return ScoreResponse(
            score=round(float(raw), 4),
            is_anomaly=bool(_iforest_model.predict(x)[0] == -1),
            model_version=ACTIVE_VERSION,
        )

    assert _lstm_scorer is not None
    if len(req.window) != _lstm_scorer.seq_len:
        raise HTTPException(
            status_code=422,
            detail=f"Expected window of exact length seq_len={_lstm_scorer.seq_len}, got {len(req.window)}.",
        )

    result = _score_observed_channels(req.window, _lstm_scorer)
    is_anom = bool(result["is_anomaly"])
    return ScoreResponse(
        score=float(result["score"]),
        is_anomaly=is_anom,
        model_version=str(result["model_version"]),
        anomaly_type=classify_anomaly_type(req.window) if is_anom else None,
    )
