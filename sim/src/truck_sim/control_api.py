"""sim-control API: per-truck outages, faults, and the scenario runner.

Bound to 127.0.0.1:8090 on the VPS (see docker-compose.yml); reach it over SSH. Commands
are queued and applied by the main loop within a moment. See control.py.
"""

from __future__ import annotations

from typing import Any

from fastapi import FastAPI, HTTPException

from . import scenario as scenario_mod
from .control import FleetControl
from .faults import FaultType
from .scenario import ScenarioError

app = FastAPI(title="truck-sim control", version="0.2.0")
app.state.control = None


def _control() -> FleetControl:
    control: FleetControl | None = app.state.control
    if control is None or not control.ready:
        raise HTTPException(503, "fleet is not running yet")
    return control


def _require_truck(control: FleetControl, truck_id: str) -> None:
    if not control.has_truck(truck_id):
        raise HTTPException(404, f"no truck {truck_id}")


@app.get("/health")
def health() -> dict[str, str]:
    return {"status": "ok"}


@app.get("/trucks")
def trucks() -> dict[str, dict[str, Any]]:
    return _control().status()


@app.post("/trucks/{truck_id}/modem/{state}")
def set_modem(truck_id: str, state: str) -> dict[str, str]:
    if state not in ("online", "offline"):
        raise HTTPException(400, "state must be online or offline")
    control = _control()
    _require_truck(control, truck_id)
    control.request_modem(truck_id, state == "online")
    return {"truck": truck_id, "modem": state}


@app.post("/trucks/{truck_id}/faults/{fault}")
def inject_fault(truck_id: str, fault: FaultType, duration_s: float = 1800) -> dict[str, Any]:
    if duration_s <= 0:
        raise HTTPException(400, "duration_s must be positive")
    control = _control()
    _require_truck(control, truck_id)
    control.request_fault(truck_id, fault, duration_s)
    return {"truck": truck_id, "fault": fault.value, "duration_s": duration_s}


@app.get("/scenarios")
def scenarios() -> list[str]:
    return scenario_mod.available(_control().scenario_dir)


@app.post("/scenarios/{name}/run")
def run_scenario(name: str) -> dict[str, Any]:
    control = _control()
    try:
        scenario = scenario_mod.load(name, control.scenario_dir)
        control.request_scenario(scenario)
    except ScenarioError as e:
        raise HTTPException(404, str(e)) from e
    return {"scenario": scenario.name, "steps": len(scenario.steps)}
