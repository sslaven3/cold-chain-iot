"""Turn one RunSpec into a simulator scenario (sim/scenarios format) and its shipment window.

Every run has the same shape, on one truck (EVAL_TRUCK), with the rest of the fleet driving
normally:

    0 min               fleet starts (afternoon)
    FAULT_AT            the case's fault (truck parked) for its length, then it drives
    ~FAULT_AT+lead      cargo crosses a can limit: the excursion starts
    excursion - offset  modem offline for spec.outage_min
    end                 TAIL_MIN after the later of the outage end and the fault end

Two cases (modes.Case):
  heat    summer_heat weather, an 80 min heat soak. The cargo crosses 29.4 °C at about
          75 min and stays over it to the end of the run, so every excursion outlasts
          the outage and Mode A always sees its tail.
  freeze  mild_day weather, a 45 min freeze (-15 °C ambient). The cargo drops below 0 °C
          at about 39 min, bottoms near -2.4 °C, and is back above 0 °C at about 65 min,
          so a 60 min outage from 30 min covers the whole excursion. Measured with the
          simulator's thermal model (tau 90 min, cargo starting at 4 °C).

So spec.failure_offset_min is the excursion start relative to the outage start, as in
architecture doc section 6: -5 means the excursion began 5 min before the outage.
HEAT_LEAD_MIN was measured with the simulator's thermal model (the excursion began 74.8
to 76.2 min into the run across truck seeds), and the score records where each excursion
really started relative to the outage, so an error here shows up in the results.
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import Any

from .modes import Case, RunSpec

EVAL_TRUCK = "TRK-07"
FAULT_AT_MIN = 10
HEAT_LEAD_MIN = 65
FAULT_MIN = 80
TAIL_MIN = 30
WEATHER = "summer_heat"
START_HOUR_UTC = 18  # 1 PM in the synthetic weather's local time: a hot afternoon

FREEZE_LEAD_MIN = 29   # below 0 °C at 39.3 min with the fault at 10 min
FREEZE_MIN = 45
FREEZE_WEATHER = "mild_day"


@dataclass(frozen=True)
class CaseShape:
    fault: str          # simulator FaultType value
    fault_min: int
    lead_min: int       # fault start to excursion start
    weather: str


SHAPES = {
    Case.HEAT: CaseShape("heat_soak", FAULT_MIN, HEAT_LEAD_MIN, WEATHER),
    Case.FREEZE: CaseShape("freeze", FREEZE_MIN, FREEZE_LEAD_MIN, FREEZE_WEATHER),
}


@dataclass(frozen=True)
class PlannedRun:
    name: str
    spec: RunSpec
    start: datetime
    duration_min: int
    scenario: dict[str, Any]

    @property
    def end(self) -> datetime:
        return self.start + timedelta(minutes=self.duration_min)


def run_name(batch: str, index: int, spec: RunSpec) -> str:
    """Scenario names must match ^[a-z0-9_]+$ (sim/src/truck_sim/scenario.py)."""
    offset = f"m{-spec.failure_offset_min}" if spec.failure_offset_min < 0 \
        else f"p{spec.failure_offset_min}"
    suffix = {Case.HEAT: "", Case.FREEZE: "_frz"}[spec.case]
    return f"eval_{batch}_{index:02d}_{spec.mode.lower()}_o{spec.outage_min}_f{offset}{suffix}"


def plan_run(batch: str, index: int, spec: RunSpec, day: datetime) -> PlannedRun:
    shape = SHAPES[spec.case]
    start = day.replace(hour=START_HOUR_UTC, minute=0, second=0, microsecond=0)
    fault_at = FAULT_AT_MIN
    fault_end = fault_at + shape.fault_min
    outage_at = FAULT_AT_MIN + shape.lead_min - spec.failure_offset_min
    outage_end = outage_at + spec.outage_min
    duration = max(outage_end, fault_end) + TAIL_MIN
    name = run_name(batch, index, spec)
    t = EVAL_TRUCK
    steps = [
        {"at_min": outage_at, "truck": t, "action": "modem", "state": "offline"},
        {"at_min": outage_end, "truck": t, "action": "modem", "state": "online"},
        {"at_min": fault_at, "truck": t, "action": "park"},
        {"at_min": fault_at, "truck": t, "action": "fault", "fault": shape.fault,
         "duration_min": shape.fault_min},
        {"at_min": fault_end, "truck": t, "action": "drive"},
    ]
    scenario = {
        "name": name,
        "description": (f"Evaluation run: {spec.case} case, mode {spec.mode}, "
                        f"{spec.outage_min} min outage, excursion expected "
                        f"{spec.failure_offset_min:+d} min from the outage start."),
        "seed": spec.seed,
        "ambient": {"provider": "synthetic", "profile": shape.weather},
        "start": start.isoformat().replace("+00:00", "Z"),
        "duration_min": duration,
        "steps": sorted(steps, key=lambda s: s["at_min"]),
    }
    return PlannedRun(name, spec, start, duration, scenario)
