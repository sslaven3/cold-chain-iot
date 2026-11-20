"""Trucks log in by X.509 certificate on the broker's TLS listener (8883).

Needs the compose broker, the certificates from scripts/make-mqtt-certs.sh, and the
ingest password from .env (the watcher listens on 1883). See tests/README.md:
    pytest -m integration
Stop the truck-sim container first; it uses the same truck ids.
"""

import os
import ssl
import threading
import time
from dataclasses import replace
from pathlib import Path

import paho.mqtt.client as mqtt
import pytest

from truck_sim.config import SimConfig
from truck_sim.control import FleetControl
from truck_sim.runner import run
from truck_sim.watch import Watcher, subscribe

pytestmark = pytest.mark.integration

HOST = os.environ.get("MQTT_HOST", "localhost")
PORT = int(os.environ.get("MQTT_PORT", "1883"))
TLS_PORT = int(os.environ.get("MQTT_TLS_PORT", "8883"))
CERTS = Path(os.environ.get(
    "MQTT_TLS_DIR", Path(__file__).resolve().parents[2] / "infra/mosquitto/certs/trucks"))
INGEST_USER = os.environ.get("MQTT_INGEST_USER", "cargo-ingest")
INGEST_PW = os.environ.get("MQTT_INGEST_PASSWORD")

needs_setup = pytest.mark.skipif(
    not (INGEST_PW and (CERTS / "TRK-01.crt").exists()),
    reason="needs MQTT_INGEST_PASSWORD and certificates (scripts/make-mqtt-certs.sh)")


def _wait_for(cond, timeout_s: float) -> bool:
    end = time.monotonic() + timeout_s
    while time.monotonic() < end:
        if cond():
            return True
        time.sleep(0.1)
    return cond()


def _client(client_id: str) -> tuple[mqtt.Client, dict]:
    seen: dict = {}
    c = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=client_id,
                    protocol=mqtt.MQTTv5)
    c.on_connect = lambda _c, _u, _f, rc, _p: seen.setdefault("connack", rc)
    c.on_publish = lambda _c, _u, mid, rc, _p: seen.setdefault(mid, rc)
    return c, seen


@needs_setup
def test_fleet_connects_by_certificate(tmp_path) -> None:
    watcher = Watcher(from_first_seen=True)
    sub = subscribe(watcher, HOST, PORT, INGEST_USER, INGEST_PW, client_id="e2e-cert-watch")
    cfg = replace(SimConfig(), mqtt_host=HOST, mqtt_port=TLS_PORT, mqtt_tls_dir=str(CERTS),
                  mqtt_truck_password="", num_trucks=2, sim_speed=50,
                  buffer_dir=str(tmp_path / "buf"), log_dir=str(tmp_path / "logs"))
    stop = threading.Event()
    sim = threading.Thread(target=run, args=(cfg, stop, "e2e-cert"), daemon=True)
    sim.start()
    try:
        trucks = {cfg.truck_id(n) for n in (1, 2)}
        assert _wait_for(lambda: all(watcher.status.get(t) == "online" for t in trucks), 10)
        time.sleep(2)
    finally:
        stop.set()
        sim.join(timeout=10)
    sub.disconnect()
    sub.loop_stop()
    streams = {tid: s for (tid, _), s in watcher.streams.items() if tid in trucks}
    assert set(streams) == trucks
    assert all(s.messages >= 5 and s.gaps_since_first_seen == 0 for s in streams.values())


@needs_setup
def test_outage_over_tls_fires_the_will_and_replays_without_loss(tmp_path) -> None:
    # Same checks as the password outage test, but the reconnect is a fresh TLS handshake.
    watcher = Watcher(from_first_seen=True)
    sub = subscribe(watcher, HOST, PORT, INGEST_USER, INGEST_PW, client_id="e2e-cert-modem")
    cfg = replace(SimConfig(), mqtt_host=HOST, mqtt_port=TLS_PORT, mqtt_tls_dir=str(CERTS),
                  mqtt_truck_password="", num_trucks=3, sim_speed=50,
                  buffer_dir=str(tmp_path / "buf"), log_dir=str(tmp_path / "logs"))
    control = FleetControl()
    stop = threading.Event()
    sim = threading.Thread(target=run, args=(cfg, stop, "e2e-cert-modem", control), daemon=True)
    sim.start()

    def messages(tid: str) -> int:
        return sum(s.messages for (t, _), s in watcher.streams.items() if t == tid)

    try:
        trucks = {cfg.truck_id(n) for n in range(1, 4)}
        assert _wait_for(lambda: all(watcher.status.get(t) == "online" for t in trucks), 10)
        time.sleep(1)
        control.request_modem("TRK-02", False)
        assert _wait_for(lambda: watcher.status.get("TRK-02") == "offline", 3)
        time.sleep(0.5)
        silent, other = messages("TRK-02"), messages("TRK-01")
        time.sleep(2)
        assert messages("TRK-02") == silent
        assert messages("TRK-01") > other
        control.request_modem("TRK-02", True)
        assert _wait_for(lambda: watcher.status.get("TRK-02") == "online", 10)
        time.sleep(2)
    finally:
        stop.set()
        sim.join(timeout=10)
    sub.disconnect()
    sub.loop_stop()

    stats = next(s for (tid, _), s in watcher.streams.items() if tid == "TRK-02")
    assert stats.gaps_since_first_seen == 0
    assert stats.duplicates == 0
    assert stats.buffered >= 5


@needs_setup
def test_a_truck_certificate_cannot_publish_as_another_truck() -> None:
    # The ACL works off the certificate's CN, not the username the client claims.
    c, seen = _client("e2e-cert-impostor")
    c.username_pw_set("TRK-02")
    c.tls_set(ca_certs=str(CERTS / "ca.crt"), certfile=str(CERTS / "TRK-01.crt"),
              keyfile=str(CERTS / "TRK-01.key"), cert_reqs=ssl.CERT_REQUIRED,
              tls_version=ssl.PROTOCOL_TLS_CLIENT)
    c.connect(HOST, TLS_PORT)
    c.loop_start()
    try:
        assert _wait_for(lambda: "connack" in seen, 5)
        assert not seen["connack"].is_failure
        mine = c.publish("wvicba/v1/trucks/TRK-01/events", "{}", qos=1).mid
        theirs = c.publish("wvicba/v1/trucks/TRK-02/events", "{}", qos=1).mid
        assert _wait_for(lambda: mine in seen and theirs in seen, 5)
        assert not seen[mine].is_failure
        assert seen[theirs].is_failure        # 135 Not authorized
    finally:
        c.disconnect()
        c.loop_stop()


@needs_setup
def test_tls_listener_refuses_a_client_without_a_certificate() -> None:
    c, _ = _client("e2e-cert-none")
    c.username_pw_set(INGEST_USER, INGEST_PW)     # a valid password is not enough here
    c.tls_set(ca_certs=str(CERTS / "ca.crt"), cert_reqs=ssl.CERT_REQUIRED,
              tls_version=ssl.PROTOCOL_TLS_CLIENT)
    with pytest.raises((ssl.SSLError, ConnectionError, OSError)):
        c.connect(HOST, TLS_PORT)
        # TLS 1.3 can report the missing certificate only on the first read
        for _ in range(20):
            if c.loop(timeout=0.2) != mqtt.MQTT_ERR_SUCCESS:
                raise ConnectionError("broker closed the connection")
