"""Fault injector and modem toggle.

Faults change the physical world (what the sensors read); the modem toggle changes
connectivity (what reaches the broker). Scenarios combine both, e.g. a heat soak that
starts during an outage, which the cloud can only detect retroactively.

TODO (Nov 4 sprint): wire into Truck.step() and the sim-control API.
"""

from __future__ import annotations

from dataclasses import dataclass
from enum import StrEnum


class FaultType(StrEnum):
    HEAT_SOAK = "heat_soak"        # parked in the sun, engine off
    FREEZE = "freeze"              # winter overnight parking
    DOOR_LEFT_OPEN = "door_open"
    ROUGH_HANDLING = "shock"
    PROBE_FAILURE = "probe_failure"


@dataclass
class ActiveFault:
    fault: FaultType
    truck_id: str
    duration_s: float
    elapsed_s: float = 0.0

    @property
    def done(self) -> bool:
        return self.elapsed_s >= self.duration_s


@dataclass
class ModemState:
    online: bool = True
    rssi_dbm: float = -75.0
