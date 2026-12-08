"""Unit tests for Task I6 Milestone 3 (tuning, threshold calibration, and FastAPI inference adapter)."""
from __future__ import annotations

import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import calibrate as Cal  # noqa: E402
import inference as Inf  # noqa: E402
import tune as Tu  # noqa: E402
from test_lstm_phase1 import CORE, write_synthetic_cira  # noqa: E402


class TestLstmPhase2(unittest.TestCase):
    def test_tune_calibrate_reload_and_score_contract(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            tmp = Path(td)
            f1 = write_synthetic_cira(tmp / "A_2024-04-10_normal.csv", n1=70, gap_s=172, n2=70, temp_offset=20.0)
            f2 = write_synthetic_cira(tmp / "A_2024-06-11_normal.csv", n1=70, gap_s=172, n2=70, temp_offset=38.0)
            art = tmp / "artifacts"

            trials = [
                Tu.TrialSpec(seq_len=15, hidden_dim=16, latent_dim=4, num_layers=1, lr=1e-3),
                Tu.TrialSpec(seq_len=15, hidden_dim=32, latent_dim=8, num_layers=1, lr=1e-3),
            ]
            sweep = Tu.run_tuning(
                Tu.TuneConfig(
                    inputs=[f1, f2],
                    operating_mode="running_only",
                    stride=5,
                    batch_size=8,
                    epochs=3,
                    device="cpu",
                    seed=42,
                    model_version="lstm-ae-test",
                    artifacts_dir=art,
                    trials=trials,
                )
            )
            self.assertEqual(sweep["n_trials"], 2)
            self.assertTrue((art / "lstm_ae_best.pt").exists())
            self.assertTrue((art / "scaler.joblib").exists())
            self.assertTrue((art / "tuning_results.csv").exists())

            meta = Cal.calibrate_threshold(
                artifacts_dir=art,
                inputs=[f1, f2],
                input_dir=tmp,
                pattern="A_*_normal.csv",
                metric="mse",
                rule="p99",
                device_name="cpu",
            )
            self.assertGreater(meta["threshold"], 0.0)
            self.assertTrue((art / "threshold_distribution.png").exists())
            self.assertTrue((art / "model_meta.json").exists())

            scorer = Inf.LSTMAnomalyScorer(artifacts_dir=art, device="cpu")
            payload = Inf.make_synthetic_payload(scorer, device_id="pump1")

            # Accepts full POST /score payload dict AND bare list of window rows
            res_dict = scorer.score_window(payload)
            res_list = scorer.score_window(payload["window"])
            self.assertEqual(res_dict, res_list)
            self.assertEqual(set(res_dict.keys()), {"score", "is_anomaly", "model_version"})
            self.assertEqual(res_dict["model_version"], "lstm-ae-test")
            self.assertIsInstance(res_dict["score"], float)
            self.assertIsInstance(res_dict["is_anomaly"], bool)

            # Out-of-distribution spike triggers higher reconstruction score and is_anomaly=True
            spiked = [dict(r) for r in payload["window"]]
            for r in spiked:
                for col in CORE:
                    r[col] = float(r[col]) + 250.0
            spike_res = scorer.score_window({"device_id": "pump1", "window": spiked})
            self.assertTrue(spike_res["is_anomaly"])
            self.assertGreater(spike_res["score"], scorer.threshold)

            # Wrong window length and missing field raise clear errors
            with self.assertRaises(ValueError):
                scorer.score_window(payload["window"][:-1])
            bad_row = [dict(r) for r in payload["window"]]
            del bad_row[0][CORE[0]]
            with self.assertRaises(KeyError):
                scorer.score_window(bad_row)

            bench = Inf.verify_and_benchmark(artifacts_dir=art, iterations=25, warmup=5, device="cpu")
            self.assertGreater(bench["latency_ms"]["p50_median"], 0.0)
            self.assertTrue((art / "latency_benchmark.json").exists())


if __name__ == "__main__":
    unittest.main()
