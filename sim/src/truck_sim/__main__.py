"""Entry point: `truck-sim` (or `python -m truck_sim`)."""

from __future__ import annotations

import logging
import signal
import threading

from .config import SimConfig
from .runner import run


def main() -> None:
    logging.basicConfig(level=logging.INFO,
                        format="%(asctime)s %(levelname)s %(name)s %(message)s")
    logging.getLogger("paho").setLevel(logging.WARNING)
    stop = threading.Event()
    # `docker stop` sends SIGTERM: shut down cleanly so trucks publish `offline`
    signal.signal(signal.SIGTERM, lambda *_: stop.set())
    signal.signal(signal.SIGINT, lambda *_: stop.set())
    # TODO (Nov 4): serve control_api.app on cfg.control_port (uvicorn, background thread).
    run(SimConfig(), stop)


if __name__ == "__main__":
    main()
