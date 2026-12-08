"""Unit tests for Task I4 feature engineering (runnable via unittest or pytest)."""
from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, str(Path(__file__).resolve().parent))
import build_features as bf  # noqa: E402
import config as C  # noqa: E402

CORE = [
    "A_ACR_Mot.PV", "A_ACR_Mot.SV", "A_ACR_Mot.TV", "A_ACR_Pmp.PV",
    "A_ACR_Pmp.SV", "A_ACR_Pmp.TV", "A_Pres.PV", "A_Temp.PV",
]


def make_csv(tmp_path: Path, n1: int = 45, gap_s: int = 172, n2: int = 12) -> Path:
    t1 = pd.date_range("2024-06-11 10:00:00", periods=n1, freq="1s", tz="UTC")
    t2 = pd.date_range(t1[-1] + pd.Timedelta(seconds=gap_s), periods=n2, freq="1s", tz="UTC")
    ts = t1.append(t2)
    n = len(ts)
    df = pd.DataFrame({"Timestamp": ts})
    for i, c in enumerate(CORE):
        df[c] = np.arange(n, dtype=float) + i
    df["Barometer"] = 1013.0
    df["Temperature"] = np.where(np.arange(n) % 5 == 0, np.nan, 20.0)
    df["is_running"] = (np.arange(n) % 2).astype(int)
    df["startup_spike"] = 0
    df["complete"] = 1
    path = tmp_path / "A_2024-06-11_normal.csv"
    df.to_csv(path, index=False)
    return path


def cfg_for(tmp_path: Path, path: Path, **kw) -> C.FeatureConfig:
    return C.FeatureConfig(
        inputs=[path],
        output_dir=tmp_path / "out",
        column_dictionary=tmp_path / "none.csv",
        **kw,
    )


class TestBuildFeatures(unittest.TestCase):
    def test_core_columns_exclude_flags_and_ambient(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            df = bf.load_file(make_csv(Path(td)))
            self.assertEqual(bf.detect_feature_columns(df, include_ambient=False), CORE)

    def test_segments_split_on_gap(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            df = bf.load_file(make_csv(Path(td)))
            self.assertEqual(bf.split_segments(df["Timestamp"]), [(0, 45), (45, 57)])

    def test_no_window_crosses_gap_and_short_segment_dropped(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            path = make_csv(tmp)
            feats, meta, _ = bf.process_file(path, cfg_for(tmp, path, window_size=30, stride=10))
            self.assertEqual(len(feats), 2)
            self.assertTrue((feats["window_end"] - feats["window_start"]).eq(pd.Timedelta(seconds=29)).all())
            self.assertEqual(meta["segments_dropped_shorter_than_window"], 1)
            self.assertEqual(meta["rows_in_dropped_segments"], 12)
            self.assertEqual(meta["rows_unused_in_segment_tails"], 5)
            # Seg 1 (45 rows, W=30, S=10): stride starts 0,10,20,30,40 -> 2 full, 3 incomplete
            # Seg 2 (12 rows, W=30, S=10): stride starts 0,10 -> 0 full, 2 incomplete
            self.assertEqual(meta["incomplete_edge_windows_dropped"], 5)

    def test_statistics_match_numpy(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            path = make_csv(tmp)
            feats, _, _ = bf.process_file(path, cfg_for(tmp, path, window_size=30, stride=10))
            x = np.arange(10, 40, dtype=float)
            row = feats.iloc[1]
            self.assertTrue(np.isclose(row["A_ACR_Mot.PV__mean"], x.mean()))
            self.assertTrue(np.isclose(row["A_ACR_Mot.PV__std"], x.std(ddof=0)))
            self.assertEqual(row["A_ACR_Mot.PV__min"], 10.0)
            self.assertEqual(row["A_ACR_Mot.PV__max"], 39.0)
            self.assertTrue(np.isclose(row["A_ACR_Mot.PV__rms"], np.sqrt(np.mean(x ** 2))))
            self.assertTrue(np.isclose(row["running_ratio"], 0.5))
            self.assertEqual(row["running_mode"], 1)

    def test_running_only_creates_gaps(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            path = make_csv(tmp)
            feats, meta, _ = bf.process_file(
                path, cfg_for(tmp, path, window_size=5, stride=1, running_only=True)
            )
            self.assertEqual(len(feats), 0)
            self.assertGreater(meta["rows_removed_not_running"], 0)

    def test_run_writes_outputs_and_metadata(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            path = make_csv(tmp)
            feats = bf.run(cfg_for(tmp, path))
            self.assertEqual(set(feats["machine_id"]), {"pump1"})
            out = tmp / "out"
            csv_file = out / "i4_features_w30_s10_all.csv"
            meta_file = out / "i4_features_w30_s10_all_metadata.json"
            self.assertTrue(csv_file.exists())
            self.assertTrue(meta_file.exists())
            meta = json.loads(meta_file.read_text(encoding="utf-8"))
            self.assertEqual(meta["n_feature_columns"], 40)


if __name__ == "__main__":
    unittest.main()
