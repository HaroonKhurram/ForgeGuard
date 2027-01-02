"""
ForgeGuard N2: MQTT replay publisher.

  --scenario normal | faults | live
      normal : replay CIRA pump1 + normal simulated pump2, pump3
      faults : replay CIRA pump1 + fault-injected simulated pump2, pump3
      live   : continuous real-time industrial stream across pump1..pump3 where
               randomly chosen pumps drift into Warning -> Critical and recover.
  --speed 1 | 5 | 10     --qos 0 | 1 | 2     --control-port 8090

Run from the simulator/ folder:
  python replay_publisher.py --scenario live --speed 1 --control-port 8090
"""
import argparse
import json
import os
import random
import socket
import threading
import time
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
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


def build_readings(pump1, scenario, hours, seed, cira_path, devices=None):
    all_machines = list(devices) if devices else ["pump1", "pump2", "pump3"]
    if pump1 == "cira" and "pump1" in all_machines:
        others = [m for m in all_machines if m != "pump1"]
        parts = [load_cira(cira_path)]
        if others:
            parts.append(load_sim(others, scenario, hours, seed))
    else:
        parts = [load_sim(all_machines, scenario, hours, seed)]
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


def status_topic(device_id, line="line1"):
    return f"factory/{line}/{device_id}/status"


def lwt_payload(device_id, status="offline", source="lwt"):
    return json.dumps({
        "device_id": device_id,
        "status": status,
        "source": source,
        "timestamp": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    })


def connect_device(device_id, a, keepalive=10):
    import paho.mqtt.client as mqtt

    client = mqtt.Client(
        mqtt.CallbackAPIVersion.VERSION2,
        client_id=f"forgeguard-pub-{device_id}-{os.getpid()}-{int(time.time() * 1000) % 100000}",
    )
    if a.username:
        client.username_pw_set(a.username, a.password)
    # FR-07: True MQTT Last Will & Testament so broker notifies backend on ungraceful drop.
    client.will_set(status_topic(device_id), lwt_payload(device_id, "offline", "lwt"), qos=1, retain=True)
    result = {}
    client.on_connect = lambda c, u, f, reason, p: result.update(reason=reason)
    client.connect(a.host, a.port, keepalive=keepalive)
    client.loop_start()
    deadline = time.monotonic() + 10
    while "reason" not in result and time.monotonic() < deadline:
        time.sleep(0.05)
    if "reason" not in result or result["reason"].is_failure:
        client.loop_stop()
        raise SystemExit(f"MQTT connect failed for {device_id}: {result.get('reason', 'timeout')}")
    client.publish(status_topic(device_id), lwt_payload(device_id, "online", "connect"), qos=1, retain=True)
    return client


def connect(a):
    return connect_device("all", a)


def _abrupt_drop_client(client):
    """Close underlying TCP socket without sending MQTT DISCONNECT so Mosquitto fires LWT."""
    try:
        sock = client.socket()
        if sock is not None:
            try:
                sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            try:
                sock.close()
            except OSError:
                pass
    except Exception:
        pass
    try:
        client.loop_stop()
    except Exception:
        pass


class DeviceManager:
    """Thread-safe MQTT connection + live LWT disconnect/reconnect manager for all pumps."""

    def __init__(self, devices, args, keepalive=10):
        self._args = args
        self._keepalive = keepalive
        self._lock = threading.Lock()
        self._clients = {}
        self._disconnected = set()
        for d in devices:
            self._clients[d] = connect_device(d, args, keepalive=keepalive)

    def disconnect_device(self, device_id):
        with self._lock:
            if device_id not in self._clients and device_id not in self._disconnected:
                return False, f"Unknown device '{device_id}'"
            client = self._clients.pop(device_id, None)
            self._disconnected.add(device_id)
        if client is not None:
            _abrupt_drop_client(client)
        return True, "disconnected_lwt"

    def reconnect_device(self, device_id):
        with self._lock:
            if device_id not in self._clients and device_id not in self._disconnected:
                return False, f"Unknown device '{device_id}'"
            already = device_id in self._clients
        if already:
            return True, "already_connected"
        client = connect_device(device_id, self._args, keepalive=self._keepalive)
        with self._lock:
            self._disconnected.discard(device_id)
            self._clients[device_id] = client
        return True, "reconnected"

    def publish(self, device_id, topic, payload, qos=1):
        with self._lock:
            client = self._clients.get(device_id)
        if client is None:
            return None
        return client.publish(topic, payload, qos=qos)

    def status_snapshot(self):
        with self._lock:
            return {
                "connected": sorted(self._clients.keys()),
                "disconnected": sorted(self._disconnected),
            }

    def close_all(self):
        with self._lock:
            clients = list(self._clients.values())
            self._clients.clear()
        for c in clients:
            try:
                c.disconnect()
                c.loop_stop()
            except Exception:
                pass


def start_control_server(manager, port):
    """Starts a lightweight local HTTP server for LWT disconnect/reconnect buttons."""

    class Handler(BaseHTTPRequestHandler):
        def _send(self, code, body):
            data = json.dumps(body).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def do_GET(self):
            if self.path == "/pumps":
                self._send(200, manager.status_snapshot())
            else:
                self._send(404, {"error": "Not found"})

        def do_POST(self):
            parts = [p for p in self.path.strip("/").split("/") if p]
            if len(parts) == 3 and parts[0] == "pumps":
                device_id, action = parts[1], parts[2]
                if action == "disconnect":
                    ok, msg = manager.disconnect_device(device_id)
                    self._send(200 if ok else 404, {"device_id": device_id, "state": msg})
                    return
                if action == "reconnect":
                    ok, msg = manager.reconnect_device(device_id)
                    self._send(200 if ok else 404, {"device_id": device_id, "state": msg})
                    return
            self._send(404, {"error": "Unknown control endpoint"})

        def log_message(self, format, *args):
            return

    server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    return server


class LivePumpFaultState:
    """Drives organic random-pump Warning -> Critical -> Warning -> Normal escalations."""

    def __init__(self, devices, seed=42):
        self.devices = list(devices)
        self.rng = random.Random(seed)
        self.tick = 0
        self.active_pump = None
        self.phase_step = 0
        self.cooldown_ticks = 12
        # Escalation profile: Normal -> Warning -> Critical -> Warning -> Normal
        self.ramp_up_ticks = 22
        self.hold_crit_ticks = 18
        self.ramp_down_ticks = 20

    def next_readings(self):
        self.tick += 1
        if self.active_pump is None:
            self.cooldown_ticks -= 1
            if self.cooldown_ticks <= 0 and self.devices:
                self.active_pump = self.rng.choice(self.devices)
                self.phase_step = 0
        else:
            self.phase_step += 1
            total = self.ramp_up_ticks + self.hold_crit_ticks + self.ramp_down_ticks
            if self.phase_step >= total:
                self.active_pump = None
                self.cooldown_ticks = self.rng.randint(10, 18)

        if self.active_pump is None:
            severity = 0.0
        elif self.phase_step < self.ramp_up_ticks:
            severity = (self.phase_step + 1) / self.ramp_up_ticks
        elif self.phase_step < self.ramp_up_ticks + self.hold_crit_ticks:
            severity = 1.0
        else:
            rem = self.phase_step - (self.ramp_up_ticks + self.hold_crit_ticks)
            severity = max(0.0, 1.0 - rem / self.ramp_down_ticks)

        readings = []
        for d in self.devices:
            vib = 34.5 + self.rng.gauss(0.0, 1.15)
            temp = 39.0 + self.rng.gauss(0.0, 0.12)
            if d == self.active_pump and severity > 0.0:
                vib += severity * 26.5   # reaches ~61.0 m/s^2 (Warning >=45, Critical >=55)
                temp += severity * 7.2   # reaches ~46.2 degC (Warning >=42, Critical >=45)
            readings.append((d, round(max(0.2, vib), 4), round(temp, 4)))
        return readings


def stream_live(manager, devices, speed, qos, seed):
    """Streams continuous 1 Hz live industrial readings indefinitely until Ctrl+C."""
    generator = LivePumpFaultState(devices, seed=seed)
    interval = 1.0 / max(1.0, speed)
    sent = 0
    # Ensure monotonic UTC timestamps that never exceed real wall-clock time
    last_stamp = datetime.now(timezone.utc) - timedelta(seconds=1)
    while True:
        loop_start = time.monotonic()
        now = datetime.now(timezone.utc)
        stamp = max(now, last_stamp + timedelta(seconds=1))
        if stamp > now + timedelta(seconds=10):
            stamp = now
        last_stamp = stamp
        iso = stamp.strftime("%Y-%m-%dT%H:%M:%SZ")

        for device_id, vib, temp in generator.next_readings():
            topic = f"factory/line1/{device_id}/telemetry"
            payload = json.dumps({
                "device_id": device_id,
                "time": iso,
                "vibration": vib,
                "temp": temp,
            })
            info = manager.publish(device_id, topic, payload, qos=qos)
            if info is not None:
                sent += 1

        if sent > 0 and sent % 60 == 0:
            print(f"[live] published {sent} readings (active_fault_pump={generator.active_pump or 'none'})")

        elapsed = time.monotonic() - loop_start
        if interval - elapsed > 0:
            time.sleep(interval - elapsed)


def replay(manager, df, speed, qos):
    duration = int(df["t"].max())
    anchor = anchor_time(datetime.now(timezone.utc), duration, speed)
    start = time.monotonic()
    sent, pending = 0, []
    for row in df.itertuples(index=False):
        wait = start + row.t / speed - time.monotonic()
        if wait > 0:
            time.sleep(wait)
        topic, payload = to_message(row, anchor)
        info = manager.publish(row.device_id, topic, payload, qos=qos) if isinstance(manager, DeviceManager) else manager.publish(topic, payload, qos=qos)
        if info is not None:
            pending.append(info)
            sent += 1
        if sent > 0 and sent % 300 == 0:
            print(f"sent {sent}/{len(df)}")
    for info in pending:
        info.wait_for_publish(timeout=10)
    delivered = sum(info.is_published() for info in pending)
    return sent, delivered, time.monotonic() - start


def main():
    p = argparse.ArgumentParser(description="ForgeGuard MQTT replay publisher (N2 + FR-07 LWT)")
    p.add_argument("--scenario", choices=["normal", "faults", "live"], default="live")
    p.add_argument("--speed", type=float, default=1, help="1, 5, 10 ...")
    p.add_argument("--qos", type=int, choices=[0, 1, 2], default=1)
    p.add_argument("--pump1", choices=["cira", "sim"], default="cira")
    p.add_argument("--device", action="append", help="Publish only for specified device_id(s), e.g. --device pump3")
    p.add_argument("--keepalive", type=int, default=10, help="MQTT keepalive seconds for LWT")
    p.add_argument("--hours", type=float, default=2, help="length of data to replay")
    p.add_argument("--seed", type=int, default=42)
    p.add_argument("--cira", type=Path, default=CIRA_DEFAULT)
    p.add_argument("--host", default=os.getenv("MQTT_BROKER_HOST", "localhost"))
    p.add_argument("--port", type=int, default=int(os.getenv("MQTT_BROKER_PORT", "1883")))
    p.add_argument("--username", default=os.getenv("MQTT_USERNAME", "forgeguard_pub"))
    p.add_argument("--password", default=os.getenv("MQTT_PASSWORD"))
    p.add_argument("--control-port", type=int, default=0, help="Optional local HTTP port (e.g. 8090) for LWT disconnect/reconnect buttons")
    a = p.parse_args()
    if a.speed < 1 or a.hours <= 0:
        p.error("--speed must be >= 1 and --hours > 0")

    devices = a.device if a.device else ["pump1", "pump2", "pump3"]
    manager = DeviceManager(devices, a, keepalive=a.keepalive)
    control_server = start_control_server(manager, a.control_port) if a.control_port > 0 else None
    if control_server:
        print(f"Control server listening on http://127.0.0.1:{a.control_port}")

    try:
        if a.scenario == "live":
            print(f"Streaming continuous live industrial telemetry for {devices} at {a.speed:g}x, QoS {a.qos}")
            stream_live(manager, devices, a.speed, a.qos, a.seed)
        else:
            df = build_readings(a.pump1, a.scenario, a.hours, a.seed, a.cira, devices=devices)
            print(f"{len(df)} messages for {devices}, about {df['t'].max() / a.speed / 60:.1f} min at {a.speed:g}x, QoS {a.qos}")
            sent, delivered, took = replay(manager, df, a.speed, a.qos)
            print(f"done: sent {sent}, delivered {delivered}, {took:.1f} s")
    except KeyboardInterrupt:
        print("stopped")
    finally:
        if control_server:
            control_server.shutdown()
        manager.close_all()


if __name__ == "__main__":
    main()
