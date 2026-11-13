"""Synthetic diurnal ambient: minimum near sunrise, maximum around 3 PM local."""

from __future__ import annotations

import math
import random
from datetime import datetime, timedelta

from .base import AmbientSample

# West Virginia is UTC-5 (EST) / UTC-4 (EDT); a fixed -5 h is close enough here.
_LOCAL_OFFSET = timedelta(hours=-5)

# Daily (low, high) in deg C, chosen against the 0.0 to 29.4 limits in product_profiles.
# mild_day keeps cargo at about 4 to 28 even in a truck parked in full sun, because solar
# gain adds up to 19 degrees (thermal.py). The other two push cargo past a limit.
PROFILES: dict[str, tuple[float, float]] = {
    "mild_day": (4.0, 10.0),
    "summer_heat": (20.0, 30.0),
    "winter_freeze": (-12.0, 1.0),
}


class SyntheticAmbient:
    def __init__(self, tmin_c: float = 18.0, tmax_c: float = 32.0, seed: int = 0,
                 noise_c: float = 0.3) -> None:
        self.tmin_c = tmin_c
        self.tmax_c = tmax_c
        self.noise_c = noise_c
        self._rng = random.Random(seed)

    def sample(self, when: datetime, lat: float, lon: float) -> AmbientSample:
        local = when + _LOCAL_OFFSET
        hour = local.hour + local.minute / 60 + local.second / 3600
        # Cosine peaking at 15:00, trough at 03:00. Good enough until NOAA lands.
        phase = math.cos((hour - 15.0) / 24.0 * 2 * math.pi)
        mid = (self.tmax_c + self.tmin_c) / 2
        amp = (self.tmax_c - self.tmin_c) / 2
        temp = mid + amp * phase + self._rng.gauss(0, self.noise_c)
        solar = max(0.0, math.sin((hour - 6.0) / 12.0 * math.pi)) if 6 <= hour <= 18 else 0.0
        humidity = max(20.0, min(95.0, 70.0 - 25.0 * phase))
        return AmbientSample(temp_c=temp, humidity_pct=humidity, solar_load=solar,
                             source="synthetic")
