"""Entry point: `truck-sim` (or `python -m truck_sim`)."""

from __future__ import annotations

import logging
import random
import time
from datetime import UTC, datetime, timedelta

from .ambient import make_provider
from .config import SimConfig
from .truck import Truck

log = logging.getLogger("truck_sim")


def main() -> None:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s %(message)s")
    cfg = SimConfig()
    rng = random.Random(cfg.seed)
    ambient = make_provider(cfg.ambient_provider, cfg.seed)
    trucks = [Truck(cfg.truck_id(n), ambient, random.Random(rng.random()))
              for n in range(1, cfg.num_trucks + 1)]
    log.info("starting %d trucks, broker %s:%d, ambient=%s, speed=%sx",
             len(trucks), cfg.mqtt_host, cfg.mqtt_port, cfg.ambient_provider, cfg.sim_speed)

    # TODO (Oct 28 sprint): MQTT client per truck (paho-mqtt v2, QoS 1, LWT on .../status,
    # username = truck id), store-and-forward via buffer.py, sim-control API on
    # cfg.control_port (uvicorn + control_api.app), ground-truth log.
    log.warning("MQTT publishing not implemented yet: logging samples only (dry run)")

    dt = timedelta(seconds=cfg.sample_interval_s)
    sim_time = datetime.now(UTC)
    while True:
        for truck in trucks:
            msg = truck.sample(sim_time, dt)
            log.debug("%s %s", cfg.topic(truck.truck_id, "telemetry"), msg)
        log.info("tick %s: %s cargo %.1f C", sim_time.isoformat(timespec="seconds"),
                 trucks[0].truck_id, trucks[0].probes[0].temp_c)
        sim_time += dt
        time.sleep(cfg.sample_interval_s / cfg.sim_speed)


if __name__ == "__main__":
    main()
