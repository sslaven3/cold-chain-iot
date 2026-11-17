"""Score one run: what the cloud stored and detected vs. the simulator's ground truth.

Pure functions over plain rows, so they are tested without a database (db.py does the I/O).
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime

from .metrics import lost_readings_pct, recall
from .truth import Sample, TrueExcursion, excursions


@dataclass(frozen=True)
class StoredReading:
    truck_id: str
    boot_id: str
    seq: int
    buffered: bool


@dataclass(frozen=True)
class StoredExcursion:
    excursion_type: str
    started_at: datetime
    ended_at: datetime | None
    detected_at: datetime        # wall clock (database now())
    detection: str               # live | retroactive


def _overlaps(t: TrueExcursion, s: StoredExcursion) -> bool:
    return (s.excursion_type == t.excursion_type and s.started_at <= t.end
            and (s.ended_at is None or s.ended_at >= t.start))


def score(*, samples: list[Sample], stored: list[StoredReading], found: list[StoredExcursion],
          truck_id: str, window: tuple[datetime, datetime], limits: tuple[float, float],
          sim_speed: float, outage_start: datetime | None = None) -> dict:
    """Metrics from architecture doc section 6, for the whole fleet and the outage truck.

    Detection delay is reported in simulated minutes: the wall-clock gap between the
    first out-of-range sample being taken and the processor storing the excursion, times
    the run's speed-up. The processor checks every 15 s of wall time, so at 30x speed the
    delay has a resolution of about 7.5 simulated minutes.
    """
    keys = {(r.truck_id, r.boot_id, r.seq) for r in stored}
    expected = {(s.truck_id, s.boot_id, s.seq) for s in samples}
    truck_expected = {k for k in expected if k[0] == truck_id}
    truck_stored = keys & truck_expected

    start, end = window
    in_window = [s for s in samples if s.truck_id == truck_id and start <= s.sim_time < end]
    true_exc = excursions(in_window, *limits)
    rows = []
    for t in true_exc:
        matches = [f for f in found if _overlaps(t, f)]
        first = min(matches, key=lambda f: f.detected_at) if matches else None
        rows.append({
            "type": t.excursion_type,
            "true_start": t.start.isoformat(),
            "true_minutes": round((t.end - t.start).total_seconds() / 60, 1),
            # The matrix's offset as it really happened (negative = before the outage)
            "start_vs_outage_min": round((t.start - outage_start).total_seconds() / 60, 1)
            if outage_start else None,
            "detected": first is not None,
            "detection": first.detection if first else None,
            "delay_sim_min": round((first.detected_at - t.start_wall).total_seconds()
                                   * sim_speed / 60, 1) if first else None,
            # How late the cloud thinks it began (Mode A misses readings from the outage)
            "start_error_min": round((min(m.started_at for m in matches) - t.start)
                                     .total_seconds() / 60, 1) if matches else None,
        })
    detected = sum(r["detected"] for r in rows)
    return {
        "readings_expected": len(expected),
        "readings_stored": len(keys & expected),
        "lost_pct": round(lost_readings_pct(len(expected), len(keys & expected)), 2),
        "duplicates_stored": len(stored) - len(keys),
        "truck_readings_expected": len(truck_expected),
        "truck_readings_stored": len(truck_stored),
        "truck_lost_pct": round(lost_readings_pct(len(truck_expected), len(truck_stored)), 2),
        "truck_buffered_stored": sum(1 for r in stored
                                     if r.truck_id == truck_id and r.buffered),
        "true_excursions": len(true_exc),
        "excursions_detected": detected,
        "recall": recall(detected, len(true_exc)),
        "stored_excursions": len(found),
        "excursions": rows,
    }
