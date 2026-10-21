"""sim-control API: scenario runner and modem/fault toggles for demos and evaluation.

Bound to 127.0.0.1:8090 on the VPS (see docker-compose.yml); reach it over SSH.
TODO (Nov 4 sprint): wire the endpoints to the running fleet.
"""

from __future__ import annotations

from fastapi import FastAPI, HTTPException

from .faults import FaultType

app = FastAPI(title="truck-sim control", version="0.1.0")


@app.get("/health")
def health() -> dict[str, str]:
    return {"status": "ok"}


@app.post("/trucks/{truck_id}/modem/{state}")
def set_modem(truck_id: str, state: str) -> dict[str, str]:
    if state not in ("online", "offline"):
        raise HTTPException(400, "state must be online or offline")
    raise HTTPException(501, "modem toggle not implemented yet")


@app.post("/trucks/{truck_id}/faults/{fault}")
def inject_fault(truck_id: str, fault: FaultType, duration_s: float = 1800) -> dict[str, str]:
    raise HTTPException(501, "fault injection not implemented yet")


@app.post("/scenarios/{name}/run")
def run_scenario(name: str) -> dict[str, str]:
    raise HTTPException(501, "scenario runner not implemented yet")
