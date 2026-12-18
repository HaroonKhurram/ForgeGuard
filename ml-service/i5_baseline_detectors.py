from pathlib import Path
import pandas as pd
from sklearn.ensemble import IsolationForest
from sklearn.metrics import precision_score, recall_score, f1_score, confusion_matrix

# I5: three baseline anomaly detectors (fixed threshold, rolling Z-score, Isolation Forest)
HERE = Path(__file__).resolve().parent
SIM = HERE.parents[0] / "simulator" / "output" / "simulated_readings.csv"
CIRA = HERE.parents[1] / "cleaned" / "A_2024-06-11_normal_running.csv"
COLS = ["vibration", "temp"]
WINDOW = 60  # seconds used for rolling statistics


# ---------- Detector 1: fixed threshold (mean +/- 3 std of normal data) ----------
def fit_limits(normal):
    limits = {}
    for c in COLS:
        m, s = normal[c].mean(), normal[c].std()
        limits[c] = (m - 3 * s, m + 3 * s)
    return limits

def fixed_threshold(data, limits):
    out = pd.Series(False, index=data.index)
    for c, (low, high) in limits.items():
        out |= (data[c] < low) | (data[c] > high)
    return out.astype(int)


# ---------- Detector 2: rolling Z-score (compare with the previous 60 s) ----------
def rolling_zscore(data):
    out = pd.Series(False, index=data.index)
    for c in COLS:
        past = data[c].shift(1).rolling(WINDOW, min_periods=10)
        z = (data[c] - past.mean()) / (past.std() + 1e-6)
        out |= z.abs() > 3
    return out.astype(int)


# ---------- Detector 3: Isolation Forest (trained on normal data only) ----------
def make_features(data):
    f = data[COLS].copy()
    for c in COLS:
        f[c + "_mean"] = data[c].rolling(WINDOW, min_periods=1).mean()
        f[c + "_std"] = data[c].rolling(WINDOW, min_periods=2).std().fillna(0)
    return f

def fit_forest(normal):
    model = IsolationForest(n_estimators=100, contamination=0.01, random_state=42)
    model.fit(make_features(normal))
    return model

def forest_predict(data, model):
    return pd.Series((model.predict(make_features(data)) == -1).astype(int), index=data.index)


# ---------- Dataset 1: simulator with injected faults (has labels) ----------
sim = pd.read_csv(SIM)
sim = sim[sim["is_running"] == 1].dropna(subset=COLS).reset_index(drop=True)
normal = sim[sim["label"] == 0]
limits = fit_limits(normal)
model = fit_forest(normal)

rows = []
for device, g in sim.groupby("device_id"):          # rolling stats per pump
    g = g.sort_values("time").reset_index(drop=True)
    preds = {
        "Fixed threshold": fixed_threshold(g, limits),
        "Rolling Z-score": rolling_zscore(g),
        "Isolation Forest": forest_predict(g, model),
    }
    for name, p in preds.items():
        tn, fp, fn, tp = confusion_matrix(g["label"], p, labels=[0, 1]).ravel()
        rows.append([device, name, tp, fp, fn, tn,
                     precision_score(g["label"], p, zero_division=0),
                     recall_score(g["label"], p, zero_division=0),
                     f1_score(g["label"], p, zero_division=0)])

table = pd.DataFrame(rows, columns=["device", "detector", "TP", "FP", "FN", "TN",
                                    "precision", "recall", "f1"]).round(3)
overall = table.groupby("detector")[["TP", "FP", "FN", "TN"]].sum()
overall["precision"] = overall["TP"] / (overall["TP"] + overall["FP"])
overall["recall"] = overall["TP"] / (overall["TP"] + overall["FN"])
overall["f1"] = 2 * overall["precision"] * overall["recall"] / (overall["precision"] + overall["recall"])
overall = overall.round(3)
print("=== Simulator data (all 3 pumps) ===")
print(overall)
table.to_csv(HERE / "i5_metrics_simulator.csv", index=False)


# ---------- Dataset 2: CIRA real pump (normal only, so no labels) ----------
cira = pd.read_csv(CIRA).rename(columns={"A_ACR_Pmp.SV": "vibration", "A_Temp.PV": "temp"})
cira = cira.dropna(subset=COLS).reset_index(drop=True)
cut = int(len(cira) * 0.7)                          # first 70% fit, last 30% test
train, test = cira.iloc[:cut], cira.iloc[cut:].reset_index(drop=True)

c_limits = fit_limits(train)
c_model = fit_forest(train)
alarm = {
    "Fixed threshold": fixed_threshold(test, c_limits).mean(),
    "Rolling Z-score": rolling_zscore(test).mean(),
    "Isolation Forest": forest_predict(test, c_model).mean(),
}
cira_table = pd.DataFrame({"false_alarm_rate": alarm}).round(4)
print("\n=== CIRA data (all normal, so every alarm is a false alarm) ===")
print(cira_table)
cira_table.to_csv(HERE / "i5_metrics_cira.csv")