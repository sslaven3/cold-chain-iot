"""Proxy vs. sensor comparison (ties back to SENG564).

Applies SENG564's rule (station TMAX > 85 F or TMIN < 32 F at origin and destination)
to each NOAA-driven run and compares that verdict with the in-truck sensor verdict.
"""

from __future__ import annotations

HEAT_C = 29.4   # 85 F
FREEZE_C = 0.0  # 32 F


def seng564_proxy_verdict(station_tmax_c: list[float], station_tmin_c: list[float]) -> str:
    """Returns the SENG564 flag for a shipment's transit days, or Incomplete with no data."""
    if not station_tmax_c and not station_tmin_c:
        return "Incomplete / Unable to Verify"
    flags = []
    if any(t > HEAT_C for t in station_tmax_c):
        flags.append("Heat Risk")
    if any(t < FREEZE_C for t in station_tmin_c):
        flags.append("Freeze Risk")
    return " + ".join(flags) if flags else "Not Flagged"

# TODO: agreement / misses / false alarms table over all NOAA-driven runs.
