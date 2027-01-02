import json
from datetime import datetime, timedelta, timezone

import replay_publisher as rp


def readings(scenario="normal", pump1="cira"):
    return rp.build_readings(pump1, scenario, 2, 42, rp.CIRA_DEFAULT)


def test_three_pumps_within_validator_limits():
    for scenario in ("normal", "faults"):
        df = readings(scenario)
        assert set(df.device_id) == {"pump1", "pump2", "pump3"}
        assert df.vibration.between(0, 100).all()
        assert df.temp.between(-20, 150).all()
        assert df.t.is_monotonic_increasing
        assert not df.duplicated(["device_id", "t"]).any()


def test_fault_scenario_differs_from_normal():
    normal, faults = readings("normal", "sim"), readings("faults", "sim")
    assert len(faults) < len(normal)  # dropped readings


def test_timestamps_never_in_future():
    now = datetime.now(timezone.utc)
    for speed in (1, 5, 10):
        anchor = rp.anchor_time(now, 7200, speed)
        for t in (0, 3600, 7200):
            assert anchor + timedelta(seconds=t) <= now + timedelta(seconds=t / speed, microseconds=1)


def test_message_matches_contract():
    row = next(readings().itertuples(index=False))
    topic, payload = rp.to_message(row, datetime(2026, 1, 1, tzinfo=timezone.utc))
    body = json.loads(payload)
    assert topic == f"factory/line1/{body['device_id']}/telemetry"
    assert set(body) == {"device_id", "time", "vibration", "temp"}
    assert body["time"].endswith("Z")


def test_lwt_topic_and_payload_contract():
    assert rp.status_topic("pump3") == "factory/line1/pump3/status"
    payload = json.loads(rp.lwt_payload("pump3", "offline", "lwt"))
    assert payload["device_id"] == "pump3"
    assert payload["status"] == "offline"
    assert payload["source"] == "lwt"
    assert payload["timestamp"].endswith("Z")
