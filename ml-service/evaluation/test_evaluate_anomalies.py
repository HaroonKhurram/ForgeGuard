"""Unit and integration tests for Task I7 four-category anomaly evaluation."""
from __future__ import annotations

from pathlib import Path

from evaluation.evaluate_anomalies import ANOMALY_CATEGORIES, EvalConfig, run_evaluation


def test_i7_evaluates_all_four_categories_with_confusion_matrices(tmp_path: Path) -> None:
    cfg = EvalConfig(hours=12.0, epochs=10, seed=42, artifacts_dir=tmp_path)
    report = run_evaluation(cfg)

    assert (tmp_path / "i7_overall_metrics.csv").exists()
    assert (tmp_path / "i7_category_metrics.csv").exists()
    assert (tmp_path / "i7_evaluation_report.json").exists()
    assert (tmp_path / "i7_confusion_matrices.png").exists()

    split = report["split_summary"]
    assert split["train_normal_windows"] > 0
    assert split["val_normal_windows"] > 0

    for cat in ANOMALY_CATEGORIES:
        assert split["test_window_counts_by_category"][cat] > 0

    lstm_cats = report["confusion_matrices"]["LSTM Autoencoder"]["categories"]
    for cat in ANOMALY_CATEGORIES:
        entry = lstm_cats[cat]
        cm = entry["confusion_matrix"]
        assert len(cm) == 2 and len(cm[0]) == 2 and len(cm[1]) == 2
        tn, fp = cm[0]
        fn, tp = cm[1]
        assert tp + fn == entry["support_anomalous"]
        assert tn + fp == entry["support_normal"]
        assert 0.0 <= entry["precision"] <= 1.0
        assert 0.0 <= entry["recall"] <= 1.0
        assert entry["recall"] > 0.5, f"Expected meaningful recall on {cat}, got {entry['recall']}"

    lstm_overall = next(r for r in report["overall_metrics"] if r["detector"] == "LSTM Autoencoder")
    fixed_overall = next(r for r in report["overall_metrics"] if r["detector"] == "Fixed Threshold")
    assert lstm_overall["f1"] > fixed_overall["f1"]
