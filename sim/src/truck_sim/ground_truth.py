"""Ground-truth log: what *really* happened to each truck, independent of what the cloud saw.

The evaluation harness scores each run against this (lost readings, missed excursions,
false "safe" intervals). One JSON line per event in logs/<run_id>/ground_truth.jsonl.
Each line has the simulated time and the wall-clock time it was written, so the harness
can turn a cloud timestamp such as detected_at back into simulated time.
"""

from __future__ import annotations

import json
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from .payload import iso


class GroundTruthLog:
    def __init__(self, log_dir: str | Path, run_id: str) -> None:
        self.path = Path(log_dir) / run_id / "ground_truth.jsonl"
        self.path.parent.mkdir(parents=True, exist_ok=True)
        self._f = self.path.open("a", encoding="utf-8")

    def record(self, sim_time: datetime, truck_id: str, kind: str, **data: Any) -> None:
        """kind examples: sample, outage_start, outage_end, fault_start, fault_end, evicted."""
        line = {"sim_time": iso(sim_time), "wall_time": iso(datetime.now(UTC)),
                "truck_id": truck_id, "kind": kind, **data}
        self._f.write(json.dumps(line) + "\n")
        self._f.flush()

    def close(self) -> None:
        self._f.close()
