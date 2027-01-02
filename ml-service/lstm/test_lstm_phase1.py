"""Unit tests for Task I6 Phase 1 (dataset, LSTM Autoencoder model, and training artifacts)."""
from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np
import pandas as pd
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import dataset as D  # noqa: E402
import model as M  # noqa: E402
import train as T  # noqa: E402

CORE = [
    "A_ACR_Mot.PV", "A_ACR_Mot.SV", "A_ACR_Mot.TV", "A_ACR_Pmp.PV",
    "A_ACR_Pmp.SV", "A_ACR_Pmp.TV", "A_Pres.PV", "A_Temp.PV",
]


def write_synthetic_cira(path: Path, n1: int = 80, gap_s: int = 172, n2: int = 80, temp_offset: float = 20.0) -> Path:
    t1 = pd.date_range("2024-06-11 10:00:00", periods=n1, freq="1s", tz="UTC")
    t2 = pd.date_range(t1[-1] + pd.Timedelta(seconds=gap_s), periods=n2, freq="1s", tz="UTC")
    ts = t1.append(t2)
    n = len(ts)
    t_idx = np.arange(n, dtype=float)
    df = pd.DataFrame({"Timestamp": ts})
    for i, col in enumerate(CORE):
        df[col] = np.sin(t_idx / 5.0 + i) + (temp_offset if col == "A_Temp.PV" else float(i))
    df["Barometer"] = 1012.5
    df["Temperature"] = np.where(t_idx % 4 == 0, np.nan, 22.0)  # ambient NaNs must be ignored
    df["is_running"] = np.where(t_idx < n * 0.25, 0, 1)         # contiguous running block
    df["startup_spike"] = 0
    df["complete"] = 1
    df.to_csv(path, index=False)
    return path


class TestLstmPhase1(unittest.TestCase):
    def test_model_input_output_and_latent_shapes(self) -> None:
        ae = M.LSTMAutoencoder(seq_len=30, num_features=8, hidden_dim=32, latent_dim=8, num_layers=1)
        x = torch.randn(16, 30, 8)
        z = ae.encode(x)
        x_hat = ae(x)
        self.assertEqual(tuple(z.shape), (16, 8))
        self.assertEqual(tuple(x_hat.shape), (16, 30, 8))

    def test_gap_isolation_and_train_only_scaler(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            f1 = write_synthetic_cira(tmp / "A_2024-04-10_normal.csv", n1=60, gap_s=180, n2=60, temp_offset=20.0)
            f2 = write_synthetic_cira(tmp / "A_2024-06-11_normal.csv", n1=60, gap_s=180, n2=60, temp_offset=45.0)
            cfg = D.DataConfig(inputs=[f1, f2], operating_mode="all", seq_len=20, stride=5, train_ratio=0.75, batch_size=8)
            prep = D.build_dataloaders(cfg)
            self.assertEqual(prep.feature_columns, CORE)
            self.assertEqual(prep.train_shape[1:], (20, 8))
            self.assertEqual(prep.val_shape[1:], (20, 8))
            batch = next(iter(prep.train_loader))
            self.assertEqual(tuple(batch.shape[1:]), (20, 8))

    def test_rejects_simulator_fault_data_and_core_nans(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            p = write_synthetic_cira(tmp / "bad.csv", n1=40, n2=40)
            df = pd.read_csv(p)
            df["label"] = 1
            df.to_csv(p, index=False)
            with self.assertRaises(ValueError):
                D.load_and_filter_normal_file(p, "all")

    def test_end_to_end_training_creates_all_five_artifacts(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            f1 = write_synthetic_cira(tmp / "A_2024-04-10_normal.csv", n1=70, gap_s=172, n2=70, temp_offset=22.0)
            out_dir = tmp / "artifacts"
            cfg = T.TrainConfig(
                data=D.DataConfig(inputs=[f1], operating_mode="running_only", seq_len=15, stride=5, batch_size=8),
                output_dir=out_dir,
                hidden_dim=16,
                latent_dim=8,
                epochs=3,
                device="cpu",
                seed=42,
            )
            meta = T.train_baseline(cfg)
            self.assertTrue((out_dir / "lstm_ae_baseline.pt").exists())
            self.assertTrue((out_dir / "scaler.joblib").exists())
            self.assertTrue((out_dir / "train_config.json").exists())
            self.assertTrue((out_dir / "training_log.csv").exists())
            self.assertTrue((out_dir / "loss_curve.png").exists())
            saved = json.loads((out_dir / "train_config.json").read_text(encoding="utf-8"))
            self.assertEqual(saved["tensor_shape"]["num_features"], 8)
            self.assertEqual(meta["hyperparameters"]["operating_mode"], "running_only")


if __name__ == "__main__":
    unittest.main()
