"""Scripted scenarios: timed steps that combine outages and faults.

A scenario is a JSON file in scenarios/. Two ways to run one:

- On its own: SIM_SCENARIO=<name> starts a fresh fleet at the scenario's start time, seed,
  and weather, runs for duration_min of simulated time, and exits. Evaluation runs use this.
- In a running fleet: POST /scenarios/<name>/run starts the steps from "now" at the current
  SIM_SPEED. start, seed, ambient, and duration_min don't apply. Demos use this.
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import Any

from .ambient import PROFILES
from .faults import FaultType

ACTIONS = ("park", "drive", "modem", "fault")
_NAME = re.compile(r"^[a-z0-9_]+$")


class ScenarioError(ValueError):
    pass


@dataclass(frozen=True)
class Step:
    at_s: float
    truck: str
    action: str
    state: str | None = None        # modem: online | offline
    fault: FaultType | None = None
    duration_s: float = 0.0         # fault


@dataclass(frozen=True)
class Scenario:
    name: str
    description: str
    seed: int
    profile: str
    start: datetime
    duration_s: float
    steps: tuple[Step, ...]
    expect: dict[str, Any] = field(default_factory=dict)


def available(directory: str | Path) -> list[str]:
    return sorted(p.stem for p in Path(directory).glob("*.json"))


def load(name: str, directory: str | Path) -> Scenario:
    if not _NAME.match(name):
        raise ScenarioError(f"bad scenario name {name!r}")
    path = Path(directory) / f"{name}.json"
    if not path.is_file():
        raise ScenarioError(f"no scenario {name!r} in {directory}")
    raw = json.loads(path.read_text(encoding="utf-8"))
    profile = raw["ambient"]["profile"]
    if profile not in PROFILES:
        raise ScenarioError(f"{name}: unknown weather profile {profile!r}")
    steps = tuple(sorted((_step(name, s) for s in raw["steps"]), key=lambda s: s.at_s))
    return Scenario(name=raw["name"], description=raw["description"], seed=raw["seed"],
                    profile=profile, start=datetime.fromisoformat(raw["start"]),
                    duration_s=raw["duration_min"] * 60.0, steps=steps,
                    expect=raw.get("expect", {}))


def _step(name: str, raw: dict[str, Any]) -> Step:
    action = raw["action"]
    if action not in ACTIONS:
        raise ScenarioError(f"{name}: unknown action {action!r}")
    at_s, truck = raw["at_min"] * 60.0, raw["truck"]
    if action == "modem":
        if raw.get("state") not in ("online", "offline"):
            raise ScenarioError(f"{name}: modem state must be online or offline")
        return Step(at_s, truck, action, state=raw["state"])
    if action == "fault":
        try:
            fault = FaultType(raw["fault"])
        except ValueError as e:
            raise ScenarioError(f"{name}: unknown fault {raw['fault']!r}") from e
        return Step(at_s, truck, action, fault=fault, duration_s=raw["duration_min"] * 60.0)
    return Step(at_s, truck, action)
