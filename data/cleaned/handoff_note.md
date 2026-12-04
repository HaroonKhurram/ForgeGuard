I3 Handoff: CIRA Pump Data Cleaning and Exploration

From: Fatima Zafar (I3) To: Amaan (I4/I6) Dataset: CIRA centrifugal pump, Zenodo record 18479728 (pump A, files A_2024-04-10.csv and A_2024-06-11.csv)

Deliverables
File	Content
A_2024-04-10_clean.csv, A_2024-06-11_clean.csv	Cleaned data on a regular 1 Hz grid, plus flag columns is_running, startup_spike, complete
A_2024-04-10_normal.csv, A_2024-06-11_normal.csv	Normal-only training subset (complete rows without startup spikes)
A_2024-04-10_normal_running.csv, A_2024-06-11_normal_running.csv	Normal subset, running rows only (is_running = 1)
column_dictionary.csv	Column names, units and descriptions (taken from the Zenodo table)
missing_summary.csv	Missing values per column, before cleaning and on the 1 s grid
cleaning_log.csv	Row counts at each cleaning stage, including running-only rows and rows near the thresholds
plots/	Overview plots of the cleaned data and histograms from the inspection step

Everything is reproducible with python clean_cira.py raw/A_2024-04-10.csv raw/A_2024-06-11.csv (run from the data/ folder). The raw CSV files are not committed to the repository.

Cleaning rules
Rows without a timestamp (blank trailing row) and rows where every sensor is empty are dropped.
Timestamps are parsed as UTC, sorted, and duplicate timestamps are dropped.
The data is placed on a regular 1-second grid. The values are sample-and-hold (about 91-92% of values equal the previous value), so gaps of up to 5 s are forward-filled. Longer gaps stay NaN; no values are invented.
Outliers are flagged, not removed:
is_running = 1 if A_Pres.PV > 5 bar (pump running), 0 if idle, empty if pressure is missing.
startup_spike = 1 if A_ACR_Mot.SV or A_ACR_Pmp.SV > 100 m/s2 (switch-on transient).
complete = 1 if all 8 core sensor columns are present in the row.
Normal-only subset = rows with complete = 1 and startup_spike = 0.
Results
	2024-04-10	2024-06-11
Raw rows	4,981	21,429
Rows after dropping empty rows	4,980	21,123
Rows on 1 s grid	7,200	21,600
Complete rows	6,982	20,939
Startup-spike rows flagged	33	0
Normal-subset rows	6,949	20,939
Share of time pump running	16.9%	20.8%
Ambient Temperature missing (raw)	0.30%	10.32%
Ambient Temperature missing (1 s grid)	0.96%	10.98%
Findings from exploration
Sampling: the 10-Apr file starts with about 28 minutes at 5 s spacing and continues at 1 s. The 11-Jun file is at 1 s. The 11-Jun file contains one gap of about 2 min 52 s (a block of 306 empty rows in the raw file), which stays NaN after cleaning.
Two operating states: A_Pres.PV is bimodal: about 0.45 bar (pump idle) and about 40-43 bar (pump running). The vibration peak values follow the same split. In the 11-Jun file, idle SV is below 1 m/s2, while running A_ACR_Pmp.SV is about 30-40 m/s2 and A_ACR_Mot.SV about 12-16 m/s2.
Switch-on transients (10-Apr): isolated SV values up to about 300 m/s2 (pump) and about 450 m/s2 (motor) occur while pressure is still idle. These are flagged as startup_spike, not deleted.
Temperature drift: A_Temp.PV (motor casing) spans about 18-31 degC on 10-Apr and about 24-47 degC on 11-Jun, so the two recordings sit at different temperature levels.
No fault labels: the dataset contains no fault or label column.
Assumptions (please confirm)
Normal operation. Because there are no fault labels, both recordings are treated as normal operation. Amaan (I4/I6) should confirm this before training.
Thresholds are data-driven. RUN_PRESSURE = 5 bar lies between the idle mode (~0.45 bar) and the running mode (~40-43 bar). SPIKE_SV = 100 m/s2 lies above running values (pump ~30-40, motor ~12-16 m/s2) and below the switch-on transients (~300 and ~450 m/s2). Both were chosen from the data, not from a specification. The number of rows with pressure between 1 and 30 bar (rows_pressure_1_to_30_bar in cleaning_log.csv) shows how few rows lie near the thresholds.
Column-name mapping. The Zenodo table lists the columns as X_..., with X_Temp.SV and X_Pres.SV. The CSV files contain A_..., with A_Temp.PV and A_Pres.PV. We assume X stands for the pump letter and mapped the two columns by meaning (motor casing temperature, outlet pressure).
Pump-to-machine mapping (M1). The mapping from CIRA pump A to the ForgeGuard machine IDs is still open and depends on the final naming (pump1/2/3 or motor1/2/3).
Notes for training
The normal subset contains both idle and running rows. Use is_running to train on running data only or to model the two states separately.
Running-only files (*_normal_running.csv) are provided; the row counts are in cleaning_log.csv (rows_normal_running). Amaan decides whether to train on running data only or on both states.
Rows with is_running empty are those where A_Pres.PV is missing.
Ambient columns (Barometer, Temperature) are not part of the 8 core columns used for complete, so they can still be NaN in the normal subset.