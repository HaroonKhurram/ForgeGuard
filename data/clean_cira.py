
"""
I3 - Clean and explore the CIRA pump recordings (ForgeGuard).

Run from the data/ folder:
    python clean_cira.py raw/A_2024-04-10.csv raw/A_2024-06-11.csv

Outputs
    cleaned/<name>_clean.csv        1 Hz grid + flag columns (nothing is deleted silently)
    cleaned/<name>_normal.csv       rows allowed for normal-only training
    cleaned/<name>_normal_running.csv  normal rows where the pump is running (is_running = 1)
    cleaned/missing_summary.csv     missing values before / after cleaning
    cleaned/column_dictionary.csv   column descriptions and units (from the Zenodo table)
    plots/<name>_clean_overview.png

Cleaning rules (all documented, all reproducible):
 1. Drop rows with no timestamp (blank trailing row) and rows where EVERY sensor is empty.
 2. Parse timestamps as UTC, sort, drop duplicate timestamps.
 3. Put the data on a regular 1-second grid. The 10-Apr file starts at 5 s spacing;
    the values are sample-and-hold, so gaps up to MAX_FILL seconds are forward-filled.
    Longer gaps stay NaN (never invented).
 4. Outliers are FLAGGED, not removed:
      is_running     = pump pressure A_Pres.PV > RUN_PRESSURE  (pump ON vs idle)
      startup_spike  = peak acceleration A_ACR_*.SV > SPIKE_SV (switch-on transients)
 5. Normal-only subset = complete rows without startup_spike.
    ASSUMPTION: the dataset has no fault labels, so we treat the recordings as
    normal operation. Confirm with the Zenodo description / team (Amaan, I4/I6).
"""
import sys
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import pandas as pd

MAX_FILL = 5          # seconds, forward-fill limit
RUN_PRESSURE = 5.0    # bar; idle mode ~0.45 bar, running mode ~40-43 bar, 5 sits between (data-driven)
SPIKE_SV = 100.0      # m/s2; running SV ~30-40 (pump), ~12-16 (motor); switch-on transients ~300/~450
CORE = ["A_ACR_Mot.PV", "A_ACR_Mot.SV", "A_ACR_Mot.TV", "A_ACR_Pmp.PV", "A_ACR_Pmp.SV",
        "A_ACR_Pmp.TV", "A_Pres.PV", "A_Temp.PV"]
AMBIENT = ["Barometer", "Temperature"]

# Source: Zenodo record 18479728 column table. The table prefixes columns with "X_" (a placeholder
# for the pump letter); our files use "A_" (pump A). Zenodo lists "X_Temp.SV" and "X_Pres.SV" while
# the CSVs have "A_Temp.PV" and "A_Pres.PV": we map them by meaning (casing temp, outlet pressure).
# TODO: confirm that mapping and the A -> pump1/2/3 mapping (M1) with the Zenodo description.
DICTIONARY = {
    "Timestamp":     ("UTC", "time of the measurement (ISO-8601, 'Z' = UTC)"),
    "A_ACR_Mot.PV":  ("m/s", "vibrational velocity measured by the motor accelerometer"),
    "A_ACR_Mot.SV":  ("m/s2", "peak value measured by the motor accelerometer"),
    "A_ACR_Mot.TV":  ("degC", "contact temperature of the motor accelerometer"),
    "A_ACR_Pmp.PV":  ("m/s", "vibrational velocity measured by the pump accelerometer"),
    "A_ACR_Pmp.SV":  ("m/s2", "peak value measured by the pump accelerometer"),
    "A_ACR_Pmp.TV":  ("degC", "contact temperature of the pump accelerometer"),
    "A_Pres.PV":     ("bar", "outlet fluid pressure from the pump (Zenodo name: X_Pres.SV)"),
    "A_Temp.PV":     ("degC", "motor casing temperature (Zenodo name: X_Temp.SV)"),
    "Barometer":     ("mbar", "atmospheric pressure"),
    "Temperature":   ("degC", "ambient temperature; 10.3% missing in the raw 11-Jun file (11.0% on the 1 s grid), 0.3% in the 10-Apr file"),
    "is_running":    ("flag (0/1)", "1 if A_Pres.PV > 5 bar (pump running), 0 if idle; empty if pressure is missing"),
    "startup_spike": ("flag (0/1)", "1 if A_ACR_Mot.SV or A_ACR_Pmp.SV > 100 m/s2 (switch-on transient), else 0"),
    "complete":      ("flag (0/1)", "1 if all 8 core sensor columns are present in that row (barometer and ambient temperature excluded), else 0"),
}


def clean(path):
    raw = pd.read_csv(path)
    sensors = [c for c in raw.columns if c != "Timestamp"]
    log = {"file": Path(path).name, "rows_raw": len(raw)}
    miss_before = raw.isna().sum()

    raw = raw.dropna(subset=["Timestamp"])
    raw = raw.dropna(subset=sensors, how="all")
    log["rows_after_dropping_empty"] = len(raw)

    raw["Timestamp"] = pd.to_datetime(raw["Timestamp"], utc=True)
    raw = raw.sort_values("Timestamp").drop_duplicates("Timestamp").set_index("Timestamp")

    grid = pd.date_range(raw.index[0], raw.index[-1], freq="1s")
    df = raw.reindex(grid).ffill(limit=MAX_FILL)
    df.index.name = "Timestamp"
    log["rows_1s_grid"] = len(df)

    df["is_running"] = (df["A_Pres.PV"] > RUN_PRESSURE).astype("Int8")
    df.loc[df["A_Pres.PV"].isna(), "is_running"] = pd.NA
    df["startup_spike"] = ((df["A_ACR_Mot.SV"] > SPIKE_SV) | (df["A_ACR_Pmp.SV"] > SPIKE_SV)).astype(int)
    df["complete"] = df[CORE].notna().all(axis=1).astype(int)

    normal = df[(df["complete"] == 1) & (df["startup_spike"] == 0)]
    running_mask = (normal["is_running"] == 1).fillna(False).astype(bool)
    log.update(rows_complete=int(df["complete"].sum()), rows_startup_spike=int(df["startup_spike"].sum()),
               rows_normal_subset=len(normal), rows_normal_running=int(running_mask.sum()),
               rows_pressure_1_to_30_bar=int(df["A_Pres.PV"].between(1, 30).sum()),
               running_share=round(float(df["is_running"].mean()), 3))
    miss = pd.DataFrame({
        "missing_raw_pct": (miss_before[sensors] / log["rows_raw"] * 100).round(2),
        "missing_clean_grid_pct": (df[sensors].isna().mean() * 100).round(2)})
    miss.insert(0, "file", Path(path).name)
    return df, normal, miss, log


def plot(df, path):
    cols = ["A_ACR_Mot.SV", "A_ACR_Pmp.SV", "A_Pres.PV", "A_Temp.PV"]
    fig, axes = plt.subplots(len(cols), 1, figsize=(11, 9), sharex=True)
    for ax, c in zip(axes, cols):
        ax.plot(df.index, df[c], lw=0.6)
        ax.set_ylabel(c)
        ax.grid(alpha=0.3)
    axes[0].set_title(f"Cleaned CIRA data: {path.name}")
    fig.tight_layout()
    fig.savefig(path.parent / f"{path.stem}_clean_overview.png", dpi=150)
    plt.close(fig)


def main(files):
    out, plots = Path("cleaned"), Path("plots")
    out.mkdir(exist_ok=True); plots.mkdir(exist_ok=True)
    miss_all, logs = [], []
    for f in files:
        stem = Path(f).stem
        df, normal, miss, log = clean(f)
        df.to_csv(out / f"{stem}_clean.csv")
        normal.to_csv(out / f"{stem}_normal.csv")
        normal[(normal["is_running"] == 1).fillna(False).astype(bool)].to_csv(out / f"{stem}_normal_running.csv")
        plot(df, plots / f"{stem}.png")
        miss_all.append(miss); logs.append(log)
        print(log)
    pd.concat(miss_all).rename_axis("column").to_csv(out / "missing_summary.csv")
    pd.DataFrame(DICTIONARY, index=["unit", "description"]).T.to_csv(
        out / "column_dictionary.csv", index_label="column")
    pd.DataFrame(logs).to_csv(out / "cleaning_log.csv", index=False)
    print("Saved in", out.resolve())


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit("Usage: python clean_cira.py raw/<file>.csv [more files]")
    main(sys.argv[1:])
