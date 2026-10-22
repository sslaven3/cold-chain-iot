"""Builds MQTT payloads matching contracts/*.schema.json."""

from __future__ import annotations

from dataclasses import dataclass
from datetime import UTC, datetime
from typing import Any

SCHEMA_VERSION = 1


def iso(ts: datetime) -> str:
    return ts.astimezone(UTC).isoformat().replace("+00:00", "Z")


@dataclass
class Gps:
    lat: float
    lon: float
    speed_kph: float = 0.0
    heading: float = 0.0


def telemetry(*, truck_id: str, boot_id: str, seq: int, event_time: datetime,
              sent_time: datetime, buffered: bool, shipment_id: str | None,
              cargo_temp_c: list[float | None], ambient_temp_c: float | None,
              humidity_pct: float | None, light_lux: float | None, shock_g: float | None,
              door_open: bool, gps: Gps, battery_pct: float, rssi_dbm: float | None,
              buffer_depth: int) -> dict[str, Any]:
    return {
        "v": SCHEMA_VERSION,
        "truck_id": truck_id,
        "boot_id": boot_id,
        "seq": seq,
        "event_time": iso(event_time),
        "sent_time": iso(sent_time),
        "buffered": buffered,
        "shipment_id": shipment_id,
        "cargo_temp_c": [None if t is None else round(t, 2) for t in cargo_temp_c],
        "ambient_temp_c": None if ambient_temp_c is None else round(ambient_temp_c, 2),
        "humidity_pct": None if humidity_pct is None else round(humidity_pct, 1),
        "light_lux": light_lux,
        "shock_g": shock_g,
        "door_open": door_open,
        "gps": {"lat": gps.lat, "lon": gps.lon, "speed_kph": gps.speed_kph,
                "heading": gps.heading % 360},
        "battery_pct": battery_pct,
        "rssi_dbm": rssi_dbm,
        "buffer_depth": buffer_depth,
    }


def event(*, truck_id: str, boot_id: str, seq: int, event_time: datetime,
          shipment_id: str | None, type: str, value: float | None = None,
          detail: str | None = None) -> dict[str, Any]:
    """Device event. sent_time/buffered are finalized by the uplink at send time."""
    return {
        "v": SCHEMA_VERSION,
        "truck_id": truck_id,
        "boot_id": boot_id,
        "seq": seq,
        "event_time": iso(event_time),
        "sent_time": iso(event_time),
        "buffered": False,
        "shipment_id": shipment_id,
        "type": type,
        "value": value,
        "detail": detail,
    }


def status(*, truck_id: str, state: str, boot_id: str | None,
           at: datetime | None) -> dict[str, Any]:
    return {"v": SCHEMA_VERSION, "truck_id": truck_id, "state": state, "boot_id": boot_id,
            "at": None if at is None else iso(at)}
