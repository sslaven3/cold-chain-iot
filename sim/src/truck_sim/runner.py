"""Runs the simulated fleet: one Truck + Uplink + MQTT client per truck, one main loop.

Simulated time advances in fixed ticks (cfg.sample_interval_s) scheduled against the
monotonic clock, so the device clock never drifts from wall time at SIM_SPEED=1.
Between ticks the loop keeps pumping uplinks, so a reconnecting truck drains its
backlog quickly instead of once per tick.
"""

from __future__ import annotations

import logging
import random
import threading
import time
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from pathlib import Path

import paho.mqtt.client as mqtt

from . import uplink as uplink_mod
from .ambient import make_provider
from .buffer import StoreAndForwardBuffer
from .config import SimConfig
from .ground_truth import GroundTruthLog
from .truck import Truck
from .uplink import Uplink

log = logging.getLogger(__name__)

_PUMP_INTERVAL_S = 0.2
_STATS_EVERY_TICKS = 30


@dataclass
class FleetMember:
    truck: Truck
    uplink: Uplink
    client: mqtt.Client
    buffer: StoreAndForwardBuffer


def run(cfg: SimConfig, stop: threading.Event, run_id: str | None = None) -> None:
    sim_start = datetime.now(UTC).replace(microsecond=0)
    run_id = run_id or sim_start.strftime("%Y%m%dT%H%M%SZ")
    rng = random.Random(cfg.seed)
    ambient = make_provider(cfg.ambient_provider, cfg.seed)
    truth = GroundTruthLog(cfg.log_dir, run_id)

    fleet: list[FleetMember] = []
    for n in range(1, cfg.num_trucks + 1):
        tid = cfg.truck_id(n)
        truck = Truck(tid, ambient, random.Random(rng.random()))
        buffer = StoreAndForwardBuffer(Path(cfg.buffer_dir) / f"{tid}.sqlite")
        if (left := buffer.depth()) > 0:
            log.info("%s: %d unsent messages from a previous run will be replayed", tid, left)
        up = Uplink(tid, buffer, cfg.max_inflight)
        up.boot_id = truck.boot_id
        client = uplink_mod.connect(cfg, up)
        fleet.append(FleetMember(truck, up, client, buffer))

    log.info("run %s: %d trucks, broker %s:%d, ambient=%s, speed=%sx",
             run_id, len(fleet), cfg.mqtt_host, cfg.mqtt_port, cfg.ambient_provider,
             cfg.sim_speed)

    for m in fleet:
        _emit(m, [m.truck.boot(sim_start)], sim_start, truth)

    dt = timedelta(seconds=cfg.sample_interval_s)
    tick_wall_s = cfg.sample_interval_s / cfg.sim_speed
    mono0 = time.monotonic()
    tick = 0
    now = sim_start
    def device_clock() -> datetime:
        """The gateway's clock: sim time between ticks too (becomes sent_time)."""
        return sim_start + timedelta(seconds=(time.monotonic() - mono0) * cfg.sim_speed)

    try:
        while not stop.is_set():
            next_due = mono0 + tick * tick_wall_s
            if time.monotonic() >= next_due:
                if (behind := time.monotonic() - next_due) > tick_wall_s:
                    log.warning("main loop is %.1f s behind schedule", behind)
                now = sim_start + tick * dt
                for m in fleet:
                    _emit(m, m.truck.step(now, dt), now, truth)
                tick += 1
                if tick % _STATS_EVERY_TICKS == 0:
                    _log_stats(fleet, now)
                next_due = mono0 + tick * tick_wall_s
            clock = device_clock()
            for m in fleet:
                m.uplink.pump(clock)
            stop.wait(max(0.0, min(_PUMP_INTERVAL_S, next_due - time.monotonic())))
    finally:
        log.info("stopping: publishing offline status")
        clock = device_clock()
        for m in fleet:
            m.uplink.pump(clock)
        for m in fleet:
            uplink_mod.close(m.client, m.uplink)
            m.uplink._apply_acks()
            m.buffer.close()
        truth.close()


def _emit(m: FleetMember, msgs: list[tuple[str, dict]], now: datetime,
          truth: GroundTruthLog) -> None:
    for kind, msg in msgs:
        m.uplink.enqueue(SimConfig.topic(m.truck.truck_id, kind), msg)
        if kind == "telemetry":
            truth.record(now, m.truck.truck_id, "sample", boot_id=msg["boot_id"],
                         seq=msg["seq"], cargo_temp_c=msg["cargo_temp_c"],
                         ambient_temp_c=msg["ambient_temp_c"], door_open=msg["door_open"],
                         speed_kph=msg["gps"]["speed_kph"])
        else:
            truth.record(now, m.truck.truck_id, "event", boot_id=msg["boot_id"],
                         seq=msg["seq"], type=msg["type"])


def _log_stats(fleet: list[FleetMember], now: datetime) -> None:
    online = sum(m.uplink.connected for m in fleet)
    backlog = sum(m.buffer.depth() for m in fleet)
    acked = sum(m.uplink.acked for m in fleet)
    log.info("sim %s: %d/%d online, %d acked, backlog %d",
             now.isoformat(timespec="seconds"), online, len(fleet), acked, backlog)
