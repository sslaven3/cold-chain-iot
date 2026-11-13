"""Simple movement: trucks drive straight lines between WV cities.

Stand-in until real road geometry lands (data/routes/, Nov 11). Each truck cycles
through parked -> driving -> unloading (door open) -> parked, so the fleet map moves,
door events happen, and parked trucks soak heat.
"""

from __future__ import annotations

import math
import random
from dataclasses import dataclass, field
from enum import StrEnum

CITIES: dict[str, tuple[float, float]] = {
    "Morgantown": (39.6295, -79.9559),
    "Charleston": (38.3498, -81.6326),
    "Wheeling": (40.0640, -80.7209),
    "Huntington": (38.4192, -82.4452),
    "Martinsburg": (39.4562, -77.9639),
    "Beckley": (37.7782, -81.1882),
    "Parkersburg": (39.2667, -81.5615),
    "Clarksburg": (39.2806, -80.3445),
    "Fairmont": (39.4851, -80.1426),
    "Elkins": (38.9262, -79.8467),
    "Lewisburg": (37.8018, -80.4456),
}

_EARTH_KM = 6371.0


def distance_km(a: tuple[float, float], b: tuple[float, float]) -> float:
    lat1, lon1, lat2, lon2 = map(math.radians, (*a, *b))
    h = (math.sin((lat2 - lat1) / 2) ** 2
         + math.cos(lat1) * math.cos(lat2) * math.sin((lon2 - lon1) / 2) ** 2)
    return 2 * _EARTH_KM * math.asin(math.sqrt(h))


def bearing_deg(a: tuple[float, float], b: tuple[float, float]) -> float:
    lat1, lon1, lat2, lon2 = map(math.radians, (*a, *b))
    y = math.sin(lon2 - lon1) * math.cos(lat2)
    x = math.cos(lat1) * math.sin(lat2) - math.sin(lat1) * math.cos(lat2) * math.cos(lon2 - lon1)
    return math.degrees(math.atan2(y, x)) % 360


class MoveState(StrEnum):
    PARKED = "parked"
    DRIVING = "driving"
    UNLOADING = "unloading"


@dataclass
class Mover:
    rng: random.Random
    city: str
    state: MoveState = MoveState.PARKED
    timer_s: float = 0.0               # time left in PARKED / UNLOADING
    held: bool = False                 # parked by a scenario until drive() is called
    destination: str | None = None
    cruise_kph: float = 0.0
    speed_kph: float = 0.0
    heading: float = 0.0
    lat: float = field(init=False)
    lon: float = field(init=False)

    def __post_init__(self) -> None:
        self.lat, self.lon = CITIES[self.city]

    @property
    def door_open(self) -> bool:
        return self.state is MoveState.UNLOADING

    @property
    def parked(self) -> bool:
        return self.held or self.state is not MoveState.DRIVING

    def park(self) -> list[str]:
        """Stop where the truck is and stay until drive(). Returns device event types."""
        events = ["door_close"] if self.door_open else []
        self.state = MoveState.PARKED
        self.speed_kph = 0.0
        self.destination = None
        self.held = True
        return events

    def drive(self) -> None:
        """Release park(): the truck leaves for its next city on the following step."""
        self.held = False
        self.timer_s = 0.0

    def advance(self, dt_s: float) -> list[str]:
        """Move forward dt_s seconds. Returns device event types that happened."""
        events: list[str] = []
        if self.held:
            return events
        if self.state is MoveState.DRIVING:
            self._drive(dt_s, events)
        else:
            self.timer_s -= dt_s
            if self.timer_s <= 0:
                if self.state is MoveState.UNLOADING:
                    events.append("door_close")
                    self.state = MoveState.PARKED
                    self.timer_s = self.rng.uniform(10 * 60, 40 * 60)
                else:
                    self._depart()
        return events

    def _depart(self) -> None:
        self.destination = self.rng.choice([c for c in CITIES if c != self.city])
        self.cruise_kph = self.rng.uniform(70, 95)
        self.heading = bearing_deg((self.lat, self.lon), CITIES[self.destination])
        self.state = MoveState.DRIVING

    def _drive(self, dt_s: float, events: list[str]) -> None:
        assert self.destination is not None
        dest = CITIES[self.destination]
        self.speed_kph = max(0.0, self.cruise_kph + self.rng.gauss(0, 4))
        step_km = self.speed_kph * dt_s / 3600
        remaining = distance_km((self.lat, self.lon), dest)
        if step_km >= remaining:
            self.lat, self.lon = dest
            self.city, self.destination = self.destination, None
            self.speed_kph = 0.0
            self.state = MoveState.UNLOADING
            self.timer_s = self.rng.uniform(5 * 60, 15 * 60)
            events.append("door_open")
            return
        # Straight-line interpolation is fine at WV distances (< 300 km)
        f = step_km / remaining
        self.lat += (dest[0] - self.lat) * f
        self.lon += (dest[1] - self.lon) * f
        self.heading = bearing_deg((self.lat, self.lon), dest)
