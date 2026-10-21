"""NOAA GHCN-D driven ambient (planned, Weeks 3-4).

Reads the prepared CSVs in sim/data/noaa/ (written by scripts/fetch_noaa.py) so runs
never depend on a live NOAA call. Interpolates hourly temperature from daily TMAX/TMIN
with the same diurnal shape as the synthetic provider.
"""

from __future__ import annotations

from datetime import datetime

from .base import AmbientSample


class NoaaAmbient:
    def __init__(self, data_dir: str = "data/noaa") -> None:
        self.data_dir = data_dir
        # TODO: load station metadata + daily TMAX/TMIN, index stations by route segment.

    def sample(self, when: datetime, lat: float, lon: float) -> AmbientSample:
        raise NotImplementedError("NOAA ambient provider not implemented yet")
