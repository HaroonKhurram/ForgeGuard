"""
ForgeGuard N2: MQTT replay publisher.

  pump1         real CIRA pump A recording (or simulated with --pump1 sim)
  pump2, pump3  simulator (I1a/I1b)

  --scenario normal | faults     --speed 1 | 5 | 10     --qos 0 | 1 | 2

Run from the simulator/ folder:
  python replay_publisher.py --scenario faults --speed 5
"""
import argparse
import json
import os
import time
from datetime import datetime, timedelta, timezone
from pathlib import Path

import pandas as pd

import simulator as sim

CIRA_DEFAULT = Path(__file__).resolve().parent.parent / "data" / "cleaned" / "A_2024-06-11_normal_running.csv"
MAX_GAP_S = 5  # longer holes in the CIRA file are shortened to this


def load_cira(path):
    """CIRA rows as (t = seconds from start, device_id, vibration, temp)."""
    df = pd.read_csv(path, parse_dates=["Timestamp"])
    df = df.dropna(subset=["A_ACR_Pmp.SV", "A_Temp.PV"])
    gap = df["Timestamp"].diff().dt.total_seconds().fillna(0).clip(upper=MAX_GAP_S)
    return pd.DataFrame({
        "t": gap.cumsum().astype(int),
        "device_id": "pump1",
        "vibration": df["A_ACR_Pmp.SV"].round(4),
        "temp": df["A_Temp.PV"].round(4),
    })


def load_sim(machines, scenario, hours, seed):
    start = "2026-01-01T00:00:00"
    df = sim.simulate(machines, hours, 1, start, seed)
    if scenario == "faults":
        df, _ = sim.inject_faults(df, 1, seed, scale=1.0)
    df["t"] = (df["time"] - pd.Timestamp(start, tz="UTC")).dt.total_seconds().astype(int)
    # "missing" faults have NaN values: they are simply not published
    return df.dropna(subset=["vibration", "temp"])[["t", "device_id", "vibration", "temp"]]


def build_readings(pump1, scenario, hours, seed, cira_path):
    if pump1 == "cira":
        parts = [load_cira(cira_path), load_sim(["pump2", "pump3"], scenario, hours, seed)]
    else:
        parts = [load_sim(["pump1", "pump2", "pump3"], scenario, hours, seed)]
    df = pd.concat(parts, ignore_index=True)
    df = df[df["t"] < hours * 3600]
    return df.sort_values(["t", "device_id"], kind="stable").reset_index(drop=True)


def anchor_time(now, duration_s, speed):
    """Data timestamp of t=0.

    Timestamps keep the data's 1 s spacing (so no duplicates at 5x/10x) and
    never run ahead of the wall clock (the C# validator rejects future ones).
    At 1x the timestamps equal real time.
    """
    return now - timedelta(seconds=duration_s * (1 - 1 / speed))


def to_message(row, anchor, line="line1"):
    stamp = anchor + timedelta(seconds=int(row.t))
    payload = {
        "device_id": row.device_id,
        "time": stamp.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "vibration": float(row.vibration),
        "temp": float(row.temp),
    }
    return f"factory/{line}/{row.device_id}/telemetry", json.dumps(payload)


def connect(a):
    import paho.mqtt.client as mqtt

    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=f"forgeguard-replay-{os.getpid()}")
    if a.username:
        client.username_pw_set(a.username, a.password)
    result = {}
    client.on_connect = lambda c, u, f, reason, p: result.update(reason=reason)
    client.connect(a.host, a.port)
    client.loop_start()
    deadline = time.monotonic() + 10
    while "reason" not in result and time.monotonic() < deadline:
        time.sleep(0.05)
    if "reason" not in result or result["reason"].is_failure:
        client.loop_stop()
        raise SystemExit(f"MQTT connect failed: {result.get('reason', 'timeout')}")
    return client


def replay(client, df, speed, qos):
    duration = int(df["t"].max())
    anchor = anchor_time(datetime.now(timezone.utc), duration, speed)
    start = time.monotonic()
    sent, pending = 0, []
    for row in df.itertuples(index=False):
        wait = start + row.t / speed - time.monotonic()
        if wait > 0:
            time.sleep(wait)
        topic, payload = to_message(row, anchor)
        pending.append(client.publish(topic, payload, qos=qos))
        sent += 1
        if sent % 300 == 0:
            print(f"sent {sent}/{len(df)}")
    for info in pending:
        info.wait_for_publish(timeout=10)
    delivered = sum(info.is_published() for info in pending)
    return sent, delivered, time.monotonic() - start


def main():
    p = argparse.ArgumentParser(description="ForgeGuard MQTT replay publisher (N2)")
    p.add_argument("--scenario", choices=["normal", "faults"], default="normal")
    p.add_argument("--speed", type=float, default=1, help="1, 5, 10 ...")
    p.add_argument("--qos", type=int, choices=[0, 1, 2], default=1)
    p.add_argument("--pump1", choices=["cira", "sim"], default="cira")
    p.add_argument("--hours", type=float, default=2, help="length of data to replay")
    p.add_argument("--seed", type=int, default=42)
    p.add_argument("--cira", type=Path, default=CIRA_DEFAULT)
    p.add_argument("--host", default=os.getenv("MQTT_BROKER_HOST", "localhost"))
    p.add_argument("--port", type=int, default=int(os.getenv("MQTT_BROKER_PORT", "1883")))
    p.add_argument("--username", default=os.getenv("MQTT_USERNAME", "forgeguard_pub"))
    p.add_argument("--password", default=os.getenv("MQTT_PASSWORD"))
    a = p.parse_args()
    if a.speed < 1 or a.hours <= 0:
        p.error("--speed must be >= 1 and --hours > 0")

    df = build_readings(a.pump1, a.scenario, a.hours, a.seed, a.cira)
    print(f"{len(df)} messages, about {df['t'].max() / a.speed / 60:.1f} min at {a.speed:g}x, QoS {a.qos}")
    client = connect(a)
    try:
        sent, delivered, took = replay(client, df, a.speed, a.qos)
        print(f"done: sent {sent}, delivered {delivered}, {took:.1f} s")
    except KeyboardInterrupt:
        print("stopped")
    finally:
        client.disconnect()
        client.loop_stop()


if __name__ == "__main__":
    main()
