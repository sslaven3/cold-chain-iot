"""Read a simulator ground-truth log (sim/logs/<run_id>/ground_truth.jsonl)."""

from __future__ import annotations

import json
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path


@dataclass(frozen=True)
class Sample:
    truck_id: str
    boot_id: str
    seq: int
    sim_time: datetime
    wall_time: datetime
    cargo_temp_c: tuple[float | None, ...]


@dataclass(frozen=True)
class TrueExcursion:
    excursion_type: str          # heat | freeze
    start: datetime              # sim time of the first out-of-range sample
    end: datetime                # sim time of the last out-of-range sample
    start_wall: datetime         # wall-clock time that first sample was taken


@dataclass(frozen=True)
class Truth:
    run_start: dict
    samples: list[Sample]
    outages: list[tuple[str, datetime, datetime | None]]  # truck, start, end (sim time)


def _ts(value: str) -> datetime:
    return datetime.fromisoformat(value.replace("Z", "+00:00"))


def load(path: str | Path) -> Truth:
    run_start: dict = {}
    samples: list[Sample] = []
    outages: list[tuple[str, datetime, datetime | None]] = []
    with Path(path).open(encoding="utf-8") as f:
        for line in f:
            row = json.loads(line)
            if row["kind"] == "run_start":
                run_start = row
            elif row["kind"] == "sample":
                samples.append(Sample(
                    truck_id=row["truck_id"], boot_id=row["boot_id"], seq=row["seq"],
                    sim_time=_ts(row["sim_time"]), wall_time=_ts(row["wall_time"]),
                    cargo_temp_c=tuple(row["cargo_temp_c"])))
            elif row["kind"] == "outage_start":
                outages.append((row["truck_id"], _ts(row["sim_time"]), None))
            elif row["kind"] == "outage_end":
                for i in range(len(outages) - 1, -1, -1):
                    truck, start, end = outages[i]
                    if truck == row["truck_id"] and end is None:
                        outages[i] = (truck, start, _ts(row["sim_time"]))
                        break
    return Truth(run_start, samples, outages)


def excursions(samples: list[Sample], min_c: float, max_c: float) -> list[TrueExcursion]:
    """Every stretch of consecutive samples with a probe out of range, per type.

    The same rule as the processor (any probe above max is heat, below min is freeze), but
    over every sample the truck took, so nothing is missing.
    """
    found: list[TrueExcursion] = []
    rules = {"heat": lambda t: t > max_c, "freeze": lambda t: t < min_c}
    ordered = sorted(samples, key=lambda s: s.sim_time)
    for kind, out in rules.items():
        first: Sample | None = None
        last: Sample | None = None
        for s in ordered:
            temps = [t for t in s.cargo_temp_c if t is not None]
            if any(out(t) for t in temps):
                first = first or s
                last = s
            elif temps and first is not None and last is not None:
                found.append(TrueExcursion(kind, first.sim_time, last.sim_time, first.wall_time))
                first = last = None
        if first is not None and last is not None:
            found.append(TrueExcursion(kind, first.sim_time, last.sim_time, first.wall_time))
    return sorted(found, key=lambda e: e.start)
