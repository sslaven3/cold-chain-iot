"""One simulated truck gateway: sensors + movement -> payloads.

Sending is the uplink's job (uplink.py); the truck only produces messages.
"""

from __future__ import annotations

import random
import secrets
from datetime import datetime, timedelta
from typing import Any

from . import payload
from .ambient import AmbientProvider
from .faults import ModemState
from .movement import CITIES, Mover
from .thermal import CargoThermalModel

# (topic kind, payload): kind is "telemetry" or "events" (contracts/README.md)
Message = tuple[str, dict[str, Any]]


class Truck:
    def __init__(self, truck_id: str, ambient: AmbientProvider, rng: random.Random,
                 start_city: str | None = None, boot_id: str | None = None) -> None:
        self.truck_id = truck_id
        # New on every process start. 8 hex chars, so a reboot can't plausibly reuse an
        # old boot_id (which would make the cloud discard new readings as duplicates).
        self.boot_id = boot_id or secrets.token_hex(4)
        self.seq = 0  # shared by telemetry and events within a boot
        self.ambient = ambient
        self.rng = rng
        city = start_city or rng.choice(list(CITIES))
        self.mover = Mover(rng, city, timer_s=rng.uniform(0, 30 * 60))
        self.probes = [CargoThermalModel(4.0), CargoThermalModel(4.0)]
        self.modem = ModemState()
        self.shipment_id: str | None = None
        self.battery_pct = 100.0

    @property
    def door_open(self) -> bool:
        return self.mover.door_open

    def _next_seq(self) -> int:
        self.seq += 1
        return self.seq

    def _event(self, sim_time: datetime, type_: str, **extra: Any) -> Message:
        return ("events", payload.event(
            truck_id=self.truck_id, boot_id=self.boot_id, seq=self._next_seq(),
            event_time=sim_time, shipment_id=self.shipment_id, type=type_, **extra))

    def boot(self, sim_time: datetime) -> Message:
        """First message after start-up."""
        return self._event(sim_time, "boot", detail=f"boot_id {self.boot_id}")

    def step(self, sim_time: datetime, dt: timedelta) -> list[Message]:
        """Advance movement and physics by dt; return this tick's messages in seq order."""
        msgs = [self._event(sim_time, ev) for ev in self.mover.advance(dt.total_seconds())]
        msgs.append(("telemetry", self.sample(sim_time, dt)))
        return msgs

    def sample(self, sim_time: datetime, dt: timedelta) -> dict[str, Any]:
        """Advance the thermal model by dt and produce one telemetry payload."""
        amb = self.ambient.sample(sim_time, self.mover.lat, self.mover.lon)
        temps = [p.step(dt.total_seconds(), amb.temp_c, amb.solar_load,
                        parked=self.mover.parked, door_open=self.door_open)
                 + self.rng.gauss(0, 0.1) for p in self.probes]
        shock = abs(self.rng.gauss(0, 0.15 if self.mover.parked else 0.4))
        # TODO: battery drain, RSSI model, light from solar load through an open door.
        return payload.telemetry(
            truck_id=self.truck_id, boot_id=self.boot_id, seq=self._next_seq(),
            event_time=sim_time, sent_time=sim_time, buffered=False,
            shipment_id=self.shipment_id, cargo_temp_c=temps, ambient_temp_c=amb.temp_c,
            humidity_pct=amb.humidity_pct, light_lux=300.0 if self.door_open else 0.5,
            shock_g=round(shock, 3), door_open=self.door_open,
            gps=payload.Gps(lat=round(self.mover.lat, 6), lon=round(self.mover.lon, 6),
                            speed_kph=round(self.mover.speed_kph, 1),
                            heading=round(self.mover.heading, 1)),
            battery_pct=self.battery_pct,
            rssi_dbm=self.modem.rssi_dbm if self.modem.online else None, buffer_depth=0,
        )
