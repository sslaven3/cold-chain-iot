"""Scoring: compare what the cloud stored and decided with the simulator's ground truth.

Metrics (architecture doc section 6): lost readings %, duplicates received vs. stored,
alert delay, timeline rebuild time, excursion recall, false "safe" intervals (target 0),
ingest throughput/latency during reconnect bursts.
"""

from __future__ import annotations


def lost_readings_pct(expected: int, stored: int) -> float:
    if expected <= 0:
        return 0.0
    return max(0.0, (expected - stored) / expected * 100.0)


def recall(true_positives: int, actual: int) -> float:
    """Excursion detection recall; defined as 1.0 when there was nothing to detect."""
    return 1.0 if actual == 0 else true_positives / actual

# TODO: alert_delay(), rebuild_time(), false_safe_intervals() over psycopg queries.
