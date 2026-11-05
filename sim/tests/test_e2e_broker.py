"""End to end against a real Mosquitto: runner -> broker -> subscriber.

Needs the compose broker and the credentials from .env (see tests/README.md):
    pytest -m integration
Stop the truck-sim container first; it uses the same truck ids.
"""

import os
import threading
import time
from dataclasses import replace

import pytest

from truck_sim.config import SimConfig
from truck_sim.control import FleetControl
from truck_sim.runner import run
from truck_sim.watch import Watcher, subscribe

pytestmark = pytest.mark.integration

HOST = os.environ.get("MQTT_HOST", "localhost")
PORT = int(os.environ.get("MQTT_PORT", "1883"))
TRUCK_PW = os.environ.get("MQTT_TRUCK_PASSWORD")
INGEST_USER = os.environ.get("MQTT_INGEST_USER", "cargo-ingest")
INGEST_PW = os.environ.get("MQTT_INGEST_PASSWORD")


def _wait_for(cond, timeout_s: float) -> bool:
    end = time.monotonic() + timeout_s
    while time.monotonic() < end:
        if cond():
            return True
        time.sleep(0.1)
    return cond()


@pytest.mark.skipif(not (TRUCK_PW and INGEST_PW), reason="MQTT credentials not set")
def test_fleet_publishes_complete_valid_streams(tmp_path) -> None:
    watcher = Watcher(validate=True)
    sub = subscribe(watcher, HOST, PORT, INGEST_USER, INGEST_PW, client_id="e2e-test-watch")
    cfg = replace(SimConfig(), mqtt_host=HOST, mqtt_port=PORT, mqtt_truck_password=TRUCK_PW,
                  num_trucks=3, sim_speed=50, buffer_dir=str(tmp_path / "buf"),
                  log_dir=str(tmp_path / "logs"))
    stop = threading.Event()
    sim = threading.Thread(target=run, args=(cfg, stop, "e2e"), daemon=True)
    sim.start()
    try:
        trucks = {cfg.truck_id(n) for n in range(1, 4)}
        assert _wait_for(lambda: all(watcher.status.get(t) == "online" for t in trucks), 10)
        time.sleep(4)  # ~20 simulated samples per truck at 50x
    finally:
        stop.set()
        sim.join(timeout=10)
    assert _wait_for(lambda: all(watcher.status.get(t) == "offline" for t in trucks), 5)
    sub.disconnect()
    sub.loop_stop()

    assert watcher.invalid == []
    streams = {tid: s for (tid, _), s in watcher.streams.items() if tid in trucks}
    assert set(streams) == trucks
    for tid, s in streams.items():
        assert s.messages >= 10, tid
        assert s.gaps == 0, tid
        assert s.duplicates == 0, tid
    # Clean shutdown drained the buffers
    from truck_sim.buffer import StoreAndForwardBuffer
    for t in trucks:
        assert StoreAndForwardBuffer(tmp_path / "buf" / f"{t}.sqlite").depth() == 0


@pytest.mark.skipif(not (TRUCK_PW and INGEST_PW), reason="MQTT credentials not set")
def test_one_truck_outage_leaves_the_others_running_and_loses_nothing(tmp_path) -> None:
    watcher = Watcher(from_first_seen=True)
    sub = subscribe(watcher, HOST, PORT, INGEST_USER, INGEST_PW, client_id="e2e-test-modem")
    cfg = replace(SimConfig(), mqtt_host=HOST, mqtt_port=PORT, mqtt_truck_password=TRUCK_PW,
                  num_trucks=3, sim_speed=50, buffer_dir=str(tmp_path / "buf"),
                  log_dir=str(tmp_path / "logs"))
    control = FleetControl()
    stop = threading.Event()
    sim = threading.Thread(target=run, args=(cfg, stop, "e2e-modem", control), daemon=True)
    sim.start()

    def messages(tid: str) -> int:
        return sum(s.messages for (t, _), s in watcher.streams.items() if t == tid)

    try:
        trucks = {cfg.truck_id(n) for n in range(1, 4)}
        assert _wait_for(lambda: all(watcher.status.get(t) == "online" for t in trucks), 10)
        time.sleep(1)
        control.request_modem("TRK-02", False)
        # The Last Will arrives at once, without waiting for the keepalive.
        assert _wait_for(lambda: watcher.status.get("TRK-02") == "offline", 3)
        time.sleep(0.5)
        silent, other = messages("TRK-02"), messages("TRK-01")
        time.sleep(2)
        assert messages("TRK-02") == silent
        assert messages("TRK-01") > other
        assert watcher.status.get("TRK-01") == "online"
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
