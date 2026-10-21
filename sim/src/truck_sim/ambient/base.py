"""The AmbientProvider interface (architecture doc section 6, "Pluggable").

If the NOAA work slips, the synthetic provider keeps everything else running.
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime
from typing import Protocol


@dataclass(frozen=True)
class AmbientSample:
    temp_c: float
    humidity_pct: float
    # 0..1, fraction of clear-sky solar load (drives solar gain on a parked truck)
    solar_load: float
    source: str  # "synthetic" or a GHCN-D station id, recorded in the ground-truth log


class AmbientProvider(Protocol):
    def sample(self, when: datetime, lat: float, lon: float) -> AmbientSample:
        """Ambient conditions at a UTC time and position."""
        ...
