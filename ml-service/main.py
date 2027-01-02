from pathlib import Path
import numpy as np
import pandas as pd
from fastapi import FastAPI
from pydantic import BaseModel, Field
from sklearn.ensemble import IsolationForest

# I8: inference service. POST /score scores one window, GET /health reports status.
SIM = Path(__file__).resolve().parents[1] / "simulator" / "output" / "simulated_readings.csv"
MODEL_VERSION = "iforest-v1"
WINDOW = 60  # readings per window

app = FastAPI(title="ForgeGuard ML service")


def window_features(vib, temp):
    """4 numbers describing one window: mean and std of vibration and temp."""
    return [np.mean(vib), np.std(vib), np.mean(temp), np.std(temp)]


def train_model():
    df = pd.read_csv(SIM)
    df = df[(df["is_running"] == 1) & (df["label"] == 0)].dropna(subset=["vibration", "temp"])
    rows = []
    for _, g in df.groupby("device_id"):
        for i in range(0, len(g) - WINDOW + 1, WINDOW):   # non-overlapping windows
            w = g.iloc[i:i + WINDOW]
            rows.append(window_features(w["vibration"], w["temp"]))
    model = IsolationForest(n_estimators=100, contamination=0.01, random_state=42)
    model.fit(np.array(rows))
    return model


model = train_model()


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


@app.get("/health")
def health():
    return {"status": "ok", "model_version": MODEL_VERSION}


@app.post("/score", response_model=ScoreResponse)
def score(req: ScoreRequest):
    vib = [r.vibration for r in req.window]
    temp = [r.temp for r in req.window]
    x = np.array([window_features(vib, temp)])
    raw = -model.score_samples(x)[0]          # higher = more unusual
    return ScoreResponse(
        score=round(float(raw), 4),
        is_anomaly=bool(model.predict(x)[0] == -1),
        model_version=MODEL_VERSION,
    )