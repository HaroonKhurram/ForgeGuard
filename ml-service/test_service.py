from fastapi.testclient import TestClient
from main import app

client = TestClient(app)


def make_window(vib, temp, n=30):
    return [{"time": f"2026-11-01T00:00:{i % 60:02d}Z", "vibration": vib, "temp": temp}
            for i in range(n)]


def test_health():
    r = client.get("/health")
    assert r.status_code == 200
    body = r.json()
    assert body["status"] == "ok"
    assert body["model_version"] == "lstm-ae-v1"
    assert body["model_backend"] == "lstm"
    assert body["window_size"] == 30


def test_normal_window_is_not_anomaly():
    r = client.post("/score", json={"device_id": "pump1", "window": make_window(34.5, 38.9, 30)})
    assert r.status_code == 200
    body = r.json()
    assert body["model_version"] == "lstm-ae-v1"
    assert body["is_anomaly"] is False


def test_abnormal_window_is_anomaly():
    r = client.post("/score", json={"device_id": "pump1", "window": make_window(60.0, 44.0, 30)})
    assert r.status_code == 200
    body = r.json()
    assert body["model_version"] == "lstm-ae-v1"
    assert body["is_anomaly"] is True


def test_short_window_rejected():
    r = client.post("/score", json={"device_id": "pump1", "window": make_window(34.5, 38.9, 10)})
    assert r.status_code == 422


def test_empty_window_rejected():
    r = client.post("/score", json={"device_id": "pump1", "window": []})
    assert r.status_code == 422
