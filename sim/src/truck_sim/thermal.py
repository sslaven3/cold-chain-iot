"""Cargo thermal model: cargo temperature lags ambient, plus solar gain and door effects.

First-order lag:  dT/dt = (T_eff - T) / tau
where T_eff = ambient + solar_gain * solar_load (+ door penalty while open).
tau and solar_gain are the parameters the ESP32 stretch goal would calibrate.
"""

from __future__ import annotations

import math
from dataclasses import dataclass


@dataclass
class ThermalParams:
    tau_min: float = 90.0           # cargo time constant, minutes (a pallet of cans is slow)
    solar_gain_c: float = 12.0      # extra effective heat on an unshaded box at full sun
    parked_multiplier: float = 1.6  # parked trucks soak more heat (no airflow)
    door_tau_min: float = 15.0      # faster exchange with ambient while the door is open


class CargoThermalModel:
    def __init__(self, initial_c: float, params: ThermalParams | None = None) -> None:
        self.temp_c = initial_c
        self.p = params or ThermalParams()

    def step(self, dt_s: float, ambient_c: float, solar_load: float,
             parked: bool = False, door_open: bool = False) -> float:
        gain = self.p.solar_gain_c * solar_load * (self.p.parked_multiplier if parked else 1.0)
        target = ambient_c + gain
        tau_s = (self.p.door_tau_min if door_open else self.p.tau_min) * 60.0
        # exact solution of the first-order ODE over dt (stable for any step size)
        self.temp_c = target + (self.temp_c - target) * math.exp(-dt_s / tau_s)
        return self.temp_c
