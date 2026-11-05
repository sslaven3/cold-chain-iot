"""Entry point: `truck-sim` (or `python -m truck_sim`)."""

from __future__ import annotations

import logging
import signal
import threading

import uvicorn

from .config import SimConfig
from .control import FleetControl
from .control_api import app
from .runner import run


def main() -> None:
    logging.basicConfig(level=logging.INFO,
                        format="%(asctime)s %(levelname)s %(name)s %(message)s")
    logging.getLogger("paho").setLevel(logging.WARNING)
    stop = threading.Event()
    # `docker stop` sends SIGTERM: shut down cleanly so trucks publish `offline`
    signal.signal(signal.SIGTERM, lambda *_: stop.set())
    signal.signal(signal.SIGINT, lambda *_: stop.set())
    cfg = SimConfig()
    control = FleetControl(cfg.scenario_dir)
    app.state.control = control
    # 0.0.0.0 inside the container; compose publishes it on the host's 127.0.0.1 only.
    server = uvicorn.Server(uvicorn.Config(app, host="0.0.0.0", port=cfg.control_port,
                                           log_level="warning"))
    threading.Thread(target=server.run, name="control-api", daemon=True).start()
    run(cfg, stop, control=control)


if __name__ == "__main__":
    main()
