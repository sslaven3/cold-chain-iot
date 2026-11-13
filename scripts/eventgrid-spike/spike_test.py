"""Checks the Event Grid MQTT behaviors the cold-chain stack depends on.

Run after provision.sh, with the simulator's virtualenv (it has paho-mqtt):

    sim/.venv/Scripts/python scripts/eventgrid-spike/spike_test.py

Tests (each prints PASS, FAIL or INFO with what was seen):
  T1  A retained message reaches a new wildcard subscriber (wvicba/v1/trucks/+/status).
  T2  A Last Will sent with retain=True is delivered live AND kept as retained.
  T3  How many QoS 1 messages queue for an offline persistent session (docs: 100 or 1 MB),
      and whether the session survives the overflow.
  T4  Which session expiry the broker grants when ingest asks for 24 hours.
  T5  Two ingest sessions under one identity share a $share subscription.
  T6  A truck can't publish to another truck's topics (per-truck access rules).

`--local HOST:PORT` runs the same tests without TLS or certificates against a
broker that allows anonymous logins (only for checking this script itself).
"""
from __future__ import annotations

import argparse
import json
import socket
import ssl
import threading
import time
import uuid
from pathlib import Path

import paho.mqtt.client as mqtt
from paho.mqtt.packettypes import PacketTypes
from paho.mqtt.properties import Properties

HERE = Path(__file__).resolve().parent
CERTS = HERE / "out" / "certs"
RUN = uuid.uuid4().hex[:6]          # keeps reruns from seeing each other's retained messages
T = "wvicba/v1/trucks"

results: list[tuple[str, str, str]] = []


def report(test: str, verdict: str, detail: str) -> None:
    results.append((test, verdict, detail))
    print(f"{test:<3} {verdict:<5} {detail}", flush=True)


class Conn:
    """One MQTT v5 client with events the tests can wait on."""

    def __init__(self, cfg, identity: str, client_id: str | None = None, *,
                 clean_start: bool = True, session_expiry: int = 0, will=None):
        self.cfg, self.identity = cfg, identity
        self.client_id = client_id or f"{identity}-{RUN}"
        self.connected = threading.Event()
        self.disconnected = threading.Event()
        self.connack = None                      # (reason_code, session_present, properties)
        self.messages: list[mqtt.MQTTMessage] = []
        self.lock = threading.Lock()
        self.pubacks: dict[int, int] = {}        # mid -> reason code value
        c = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=self.client_id,
                        protocol=mqtt.MQTTv5)
        c.username_pw_set(identity)              # Event Grid: username = authentication name
        if not cfg.local:
            c.tls_set(certfile=str(CERTS / f"{identity}.crt"), keyfile=str(CERTS / f"{identity}.key"),
                      cert_reqs=ssl.CERT_REQUIRED, tls_version=ssl.PROTOCOL_TLS_CLIENT)
        if will:
            c.will_set(*will)
        c.on_connect = self._on_connect
        c.on_disconnect = lambda *a: self.disconnected.set()
        c.on_message = self._on_message
        c.on_publish = self._on_publish
        self.c = c
        props = Properties(PacketTypes.CONNECT)
        if session_expiry:
            props.SessionExpiryInterval = session_expiry
        self._connect_args = dict(clean_start=clean_start, properties=props)

    def _on_connect(self, c, u, flags, rc, props):
        self.connack = (rc, flags.session_present, props)
        self.connected.set()

    def _on_message(self, c, u, msg):
        with self.lock:
            self.messages.append(msg)

    def _on_publish(self, c, u, mid, rc, props):
        self.pubacks[mid] = rc.value

    def open(self, timeout: float = 15) -> bool:
        try:
            self.c.connect(self.cfg.host, self.cfg.port, keepalive=30, **self._connect_args)
        except (OSError, ssl.SSLError) as e:     # TLS or network failure before CONNACK
            self.error = repr(e)
            return False
        self.c.loop_start()
        ok = self.connected.wait(timeout) and not self.connack[0].is_failure
        if not ok:
            self.c.loop_stop()
        return ok

    def why(self) -> str:
        if getattr(self, "error", None):
            return self.error
        return f"CONNACK {self.connack[0]}" if self.connack else "no CONNACK (timed out)"

    def subscribe(self, topic: str) -> None:
        self.c.subscribe(topic, qos=1)
        time.sleep(2)                            # let SUBACK and retained messages arrive

    def publish(self, topic: str, payload: str, retain: bool = False) -> int:
        info = self.c.publish(topic, payload, qos=1, retain=retain)
        info.wait_for_publish(10)
        time.sleep(0.05)                         # on_publish may land just after
        return self.pubacks.get(info.mid, -1)

    def received(self, topic: str) -> list[mqtt.MQTTMessage]:
        with self.lock:
            return [m for m in self.messages if m.topic == topic]

    def wait_for(self, topic: str, timeout: float = 15) -> list[mqtt.MQTTMessage]:
        end = time.monotonic() + timeout
        while time.monotonic() < end and not self.received(topic):
            time.sleep(0.2)
        return self.received(topic)

    def close(self) -> None:
        self.c.disconnect()
        self.c.loop_stop()

    def kill(self) -> None:
        """Drop the TCP connection without DISCONNECT, like a truck losing power."""
        self.c.loop_stop()
        sock = self.c.socket()
        if sock is not None:
            try:
                sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            sock.close()


def status(state: str) -> str:
    return json.dumps({"state": state, "run": RUN})


def t1_retained_wildcard(cfg) -> None:
    topic = f"{T}/TRK-01/status"
    truck = Conn(cfg, "TRK-01")
    if not truck.open():
        return report("T1", "FAIL", f"TRK-01 couldn't connect: {truck.why()}")
    rc = truck.publish(topic, status("online"), retain=True)
    truck.close()
    time.sleep(2)
    watch = Conn(cfg, "truck-watch")
    if not watch.open():
        return report("T1", "FAIL", f"truck-watch couldn't connect: {watch.why()}")
    watch.subscribe(f"{T}/+/status")
    got = [m for m in watch.wait_for(topic, 10) if RUN in m.payload.decode(errors="replace")]
    watch.close()
    if got and got[0].retain:
        report("T1", "PASS", "new wildcard subscriber got the retained status (retain flag set)")
    elif got:
        report("T1", "FAIL", "got the status but without the retain flag")
    else:
        report("T1", "FAIL", f"no retained status arrived (PUBACK reason {rc})")


def t2_retained_will(cfg) -> None:
    topic = f"{T}/TRK-02/status"
    live = Conn(cfg, "truck-watch", f"truck-watch-live-{RUN}")
    if not live.open():
        return report("T2", "FAIL", f"truck-watch couldn't connect: {live.why()}")
    live.subscribe(topic)
    truck = Conn(cfg, "TRK-02", will=(topic, status("offline"), 1, True))
    if not truck.open():
        live.close()
        return report("T2", "FAIL", f"TRK-02 couldn't connect: {truck.why()}")
    truck.publish(topic, status("online"), retain=True)
    time.sleep(1)
    truck.kill()

    def offline(msgs):
        return [m for m in msgs if b'"offline"' in m.payload and RUN.encode() in m.payload]

    end = time.monotonic() + 90                  # broker notices the dropped socket
    while time.monotonic() < end and not offline(live.received(topic)):
        time.sleep(0.5)
    live_got = bool(offline(live.received(topic)))
    live.close()

    fresh = Conn(cfg, "truck-watch", f"truck-watch-fresh-{RUN}")
    fresh.open()
    fresh.subscribe(f"{T}/+/status")
    msgs = fresh.wait_for(topic, 10)
    fresh.close()
    kept = offline(msgs)
    kept_retained = bool(kept) and kept[-1].retain
    latest = msgs[-1].payload.decode(errors="replace") if msgs else "nothing"
    if live_got and kept_retained:
        report("T2", "PASS", "Last Will delivered live and kept as the retained status")
    else:
        report("T2", "FAIL", f"Last Will live={live_got}, retained={kept_retained}; "
                             f"a new subscriber saw: {latest}")


def t3_t4_offline_queue(cfg, count: int) -> None:
    sub = f"$share/ingest/{T}/+/telemetry"
    cid = f"cargo-ingest-q-{RUN}"
    ingest = Conn(cfg, "cargo-ingest", cid, clean_start=True, session_expiry=86400)
    if not ingest.open():
        report("T4", "INFO", f"86400 s session expiry refused ({ingest.why()}); retrying with 8 h")
        ingest = Conn(cfg, "cargo-ingest", cid, clean_start=True, session_expiry=28800)
        if not ingest.open():
            return report("T3", "FAIL", f"cargo-ingest couldn't connect: {ingest.why()}")
    granted = getattr(ingest.connack[2], "SessionExpiryInterval", None)
    report("T4", "INFO", f"asked for 86400 s; broker granted "
                         f"{granted if granted is not None else 'what was asked (no override sent)'}")
    ingest.subscribe(sub)
    ingest.close()

    truck = Conn(cfg, "TRK-01", f"TRK-01-q-{RUN}")
    if not truck.open():
        return report("T3", "FAIL", f"TRK-01 couldn't connect: {truck.why()}")
    topic = f"{T}/TRK-01/telemetry"
    acked = 0
    for i in range(count):
        if truck.publish(topic, json.dumps({"run": RUN, "seq": i})) < 128:
            acked += 1
        time.sleep(0.12)                         # stay under a 10/s per-client publish cap
    truck.close()

    again = Conn(cfg, "cargo-ingest", cid, clean_start=False, session_expiry=86400)
    if not again.open():
        return report("T3", "FAIL", f"cargo-ingest couldn't reconnect: {again.why()}")
    present = again.connack[1]
    time.sleep(15)
    seqs = sorted({json.loads(m.payload)["seq"] for m in again.received(topic)
                   if RUN.encode() in m.payload})
    again.close()
    span = f"seq {seqs[0]}-{seqs[-1]}" if seqs else "none"
    report("T3", "INFO", f"published {count} ({acked} acked) while ingest was offline; "
                         f"session present on reconnect: {present}; delivered {len(seqs)} ({span})")


def t5_two_ingest_sessions(cfg) -> None:
    sub = f"$share/ingest/{T}/+/events"
    a = Conn(cfg, "cargo-ingest", f"cargo-ingest-a-{RUN}")
    b = Conn(cfg, "cargo-ingest", f"cargo-ingest-b-{RUN}")
    if not a.open():
        return report("T5", "FAIL", f"first session couldn't connect: {a.why()}")
    if not b.open():
        a.close()
        return report("T5", "FAIL", f"second session under the same identity refused: {b.why()}")
    time.sleep(2)
    if a.disconnected.is_set():
        b.close()
        return report("T5", "FAIL", "second session kicked the first one off")
    a.subscribe(sub)
    b.subscribe(sub)
    truck = Conn(cfg, "TRK-01", f"TRK-01-s-{RUN}")
    truck.open()
    topic = f"{T}/TRK-01/events"
    for i in range(20):
        truck.publish(topic, json.dumps({"run": RUN, "n": i}))
        time.sleep(0.12)
    truck.close()
    time.sleep(5)
    na, nb = len(a.received(topic)), len(b.received(topic))
    a.close()
    b.close()
    verdict = "PASS" if na + nb == 20 and na and nb else "FAIL"
    report("T5", verdict, f"20 published; session A got {na}, session B got {nb}")


def t6_cross_truck_publish(cfg) -> None:
    truck = Conn(cfg, "TRK-01", f"TRK-01-acl-{RUN}")
    if not truck.open():
        return report("T6", "FAIL", f"TRK-01 couldn't connect: {truck.why()}")
    rc = truck.publish(f"{T}/TRK-02/telemetry", json.dumps({"run": RUN}))
    time.sleep(1)
    dropped = truck.disconnected.is_set()
    truck.close()
    if rc >= 128 or dropped:
        report("T6", "PASS", f"denied (PUBACK reason {rc}, disconnected={dropped})")
    else:
        report("T6", "FAIL", f"TRK-01 published to TRK-02's topic (PUBACK reason {rc})")


def load_cfg() -> argparse.Namespace:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--local", metavar="HOST:PORT", help="plain MQTT, no certs (script self-check)")
    ap.add_argument("--queue-count", type=int, default=150, help="messages to send for T3")
    cfg = ap.parse_args()
    if cfg.local:
        cfg.host, port = cfg.local.rsplit(":", 1)
        cfg.port = int(port)
        return cfg
    env = {}
    path = HERE / "out" / "spike.env"
    if path.exists():
        for line in path.read_text().splitlines():
            if "=" in line:
                k, v = line.split("=", 1)
                env[k.strip()] = v.strip()
    if not env.get("HOST"):
        ap.error(f"no HOST in {path}; run provision.sh first")
    cfg.host, cfg.port = env["HOST"], 8883
    return cfg


def main() -> None:
    cfg = load_cfg()
    print(f"Broker {cfg.host}:{cfg.port}, run id {RUN}\n")
    for test in (t1_retained_wildcard, t2_retained_will,
                 lambda c: t3_t4_offline_queue(c, c.queue_count),
                 t5_two_ingest_sessions, t6_cross_truck_publish):
        try:
            test(cfg)
        except Exception as e:                   # keep going; one broken test shouldn't hide the rest
            report("--", "ERROR", f"{getattr(test, '__name__', 'test')}: {e!r}")
    print("\nSummary")
    for test, verdict, detail in results:
        print(f"  {test:<3} {verdict:<5} {detail}")


if __name__ == "__main__":
    main()
