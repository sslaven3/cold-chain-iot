"""One simulated truck gateway: sensors -> payload -> buffer -> (modem) -> broker."""

from __future__ import annotations

import random
import secrets
from datetime import datetime, timedelta
from typing import Any, Protocol

from . import payload
from .ambient import AmbientProvider
from .faults import ModemState
from .thermal import CargoThermalModel


class Publisher(Protocol):
    def publish(self, topic: str, message: dict[str, Any]) -> None: ...


class Truck:
    def __init__(self, truck_id: str, ambient: AmbientProvider, rng: random.Random,
                 start_lat: float = 39.6295, start_lon: float = -79.9559) -> None:
        self.truck_id = truck_id
        self.boot_id = secrets.token_hex(2)  # new on every (simulated) reboot
        self.seq = 0
        self.ambient = ambient
        self.rng = rng
        self.gps = payload.Gps(lat=start_lat, lon=start_lon)
        self.probes = [CargoThermalModel(4.0), CargoThermalModel(4.0)]
        self.modem = ModemState()
        self.shipment_id: str | None = None
        self.door_open = False
        self.battery_pct = 100.0

    def sample(self, sim_time: datetime, dt: timedelta) -> dict[str, Any]:
        """Advance physics by dt and produce one telemetry payload."""
        amb = self.ambient.sample(sim_time, self.gps.lat, self.gps.lon)
        parked = self.gps.speed_kph == 0
        temps = [p.step(dt.total_seconds(), amb.temp_c, amb.solar_load, parked, self.door_open)
                 + self.rng.gauss(0, 0.1) for p in self.probes]
        self.seq += 1
        # TODO: route following (GeoJSON), light/shock models, battery drain, RSSI model.
        return payload.telemetry(
            truck_id=self.truck_id, boot_id=self.boot_id, seq=self.seq,
            event_time=sim_time, sent_time=sim_time, buffered=False,
            shipment_id=self.shipment_id, cargo_temp_c=temps, ambient_temp_c=amb.temp_c,
            humidity_pct=amb.humidity_pct, light_lux=300.0 if self.door_open else 0.5,
            shock_g=round(abs(self.rng.gauss(0, 0.05)), 3), door_open=self.door_open,
            gps=self.gps, battery_pct=self.battery_pct,
            rssi_dbm=self.modem.rssi_dbm if self.modem.online else None, buffer_depth=0,
        )
