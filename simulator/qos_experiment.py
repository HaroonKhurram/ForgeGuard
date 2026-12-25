"""
ForgeGuard N6: MQTT QoS 0/1/2 experiment.

Publishes the same N telemetry messages at one QoS level and counts what the
subscriber receives. With --outage, the subscriber goes offline in the middle
of the run and then comes back (persistent session).

  python qos_experiment.py --qos 0
  python qos_experiment.py --qos 1 --outage

Each run appends one row to output/qos_results.csv.
"""
import argparse
import csv
import json
import os
import time
import uuid
from pathlib import Path

import paho.mqtt.client as mqtt

TOPIC = "factory/line1/pump1/telemetry"


def make_client(client_id, user, password, clean):
    c = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=client_id, clean_session=clean)
    c.username_pw_set(user, password)
    return c


def wait_for(condition, timeout=10, what="broker"):
    end = time.monotonic() + timeout
    while not condition():
        if time.monotonic() > end:
            raise SystemExit(f"timed out waiting for {what} (check broker and passwords)")
        time.sleep(0.02)


def main():
    p = argparse.ArgumentParser(description="MQTT QoS experiment (N6)")
    p.add_argument("--qos", type=int, choices=[0, 1, 2], required=True)
    p.add_argument("--count", type=int, default=600)
    p.add_argument("--rate", type=float, default=30, help="messages per second")
    p.add_argument("--outage", action="store_true", help="subscriber offline for the middle third")
    p.add_argument("--host", default="localhost")
    p.add_argument("--port", type=int, default=1883)
    a = p.parse_args()
    pub_pw, sub_pw = os.getenv("MQTT_PASSWORD"), os.getenv("MQTT_SUB_PASSWORD")
    if not pub_pw or not sub_pw:
        p.error("set MQTT_PASSWORD (publisher) and MQTT_SUB_PASSWORD (subscriber)")

    received, subscribed = [], []
    sub = make_client(f"qos-sub-{uuid.uuid4().hex[:8]}", "forgeguard_sub", sub_pw, clean=False)
    sub.on_connect = lambda c, *_: c.subscribe(TOPIC, a.qos)
    sub.on_subscribe = lambda *_: subscribed.append(True)
    sub.on_message = lambda c, u, m: received.append(json.loads(m.payload).get("seq"))
    sub.connect(a.host, a.port)
    sub.loop_start()
    wait_for(lambda: subscribed, what="subscription")

    pub = make_client(f"qos-pub-{uuid.uuid4().hex[:8]}", "forgeguard_pub", pub_pw, clean=True)
    pub.connect(a.host, a.port)
    pub.loop_start()
    wait_for(pub.is_connected, what="publisher connection")

    off_at, on_at = a.count // 3, 2 * a.count // 3
    start = time.monotonic()
    infos = []
    for seq in range(a.count):
        if a.outage and seq == off_at:
            sub.disconnect()
            sub.loop_stop()
            print("subscriber offline")
        if a.outage and seq == on_at:
            sub.reconnect()
            sub.loop_start()
            print("subscriber back")
        body = {"device_id": "pump1", "seq": seq, "vibration": 34.5, "temp": 39.0,
                "time": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())}
        infos.append(pub.publish(TOPIC, json.dumps(body), qos=a.qos))
        time.sleep(max(0, start + (seq + 1) / a.rate - time.monotonic()))
    for info in infos:
        info.wait_for_publish(timeout=10)
    time.sleep(3)  # let queued messages arrive

    unique = len(set(received))
    row = dict(qos=a.qos, outage=int(a.outage), sent=a.count, received_unique=unique,
               duplicates=len(received) - unique, lost=a.count - unique,
               loss_percent=round(100 * (a.count - unique) / a.count, 2))

    # remove the persistent session from the broker
    sub.disconnect()
    sub.loop_stop()
    cleanup = make_client(sub._client_id.decode(), "forgeguard_sub", sub_pw, clean=True)
    cleanup.connect(a.host, a.port)
    cleanup.loop_start()
    time.sleep(0.5)
    cleanup.disconnect()
    cleanup.loop_stop()
    pub.disconnect()
    pub.loop_stop()

    out = Path("output") / "qos_results.csv"
    out.parent.mkdir(exist_ok=True)
    new = not out.exists()
    with out.open("a", newline="") as f:
        w = csv.DictWriter(f, fieldnames=row)
        if new:
            w.writeheader()
        w.writerow(row)
    print(row)


if __name__ == "__main__":
    main()
