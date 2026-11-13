"""Runtime control of the fleet: modem toggles, faults, and scenario steps.

The control API runs on its own thread, but trucks, SQLite buffers, and the ground-truth
log belong to the main loop. So API calls only queue a command here, and the main loop
applies queued commands and due scenario steps through apply().
"""

from __future__ import annotations

import heapq
import itertools
import logging
import queue
from collections.abc import Callable
from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import TYPE_CHECKING, Any

from . import uplink as uplink_mod
from .config import SimConfig
from .faults import FaultType
from .ground_truth import GroundTruthLog
from .scenario import Scenario, ScenarioError, Step

if TYPE_CHECKING:
    from .runner import FleetMember

log = logging.getLogger(__name__)


@dataclass
class Link:
    """How a truck's connection is dropped and restored. Tests swap in fakes."""
    modem_off: Callable[[FleetMember], None]
    modem_on: Callable[[FleetMember], None]


class FleetControl:
    def __init__(self, scenario_dir: str = "scenarios") -> None:
        self.scenario_dir = scenario_dir
        self._commands: queue.SimpleQueue[Callable[[datetime], None]] = queue.SimpleQueue()
        self._members: dict[str, FleetMember] = {}
        self._truth: GroundTruthLog | None = None
        self._link: Link | None = None
        self._due: list[tuple[datetime, int, Step]] = []
        self._order = itertools.count()
        self._snapshot: dict[str, dict[str, Any]] = {}

    def attach(self, members: dict[str, FleetMember], cfg: SimConfig,
               truth: GroundTruthLog, link: Link | None = None) -> None:
        self._members = members
        self._truth = truth
        self._link = link or Link(lambda m: uplink_mod.modem_off(m.client),
                                  lambda m: uplink_mod.modem_on(cfg, m.client))
        self.refresh()

    # ------------------------------------------------------------------- any thread

    @property
    def ready(self) -> bool:
        return self._link is not None

    def has_truck(self, truck_id: str) -> bool:
        return truck_id in self._members

    def request_modem(self, truck_id: str, online: bool) -> None:
        self._commands.put(lambda now: self._set_modem(truck_id, online, now))

    def request_fault(self, truck_id: str, fault: FaultType, duration_s: float) -> None:
        self._commands.put(lambda now: self._inject(truck_id, fault, duration_s, now))

    def request_scenario(self, scenario: Scenario) -> None:
        missing = {s.truck for s in scenario.steps} - self._members.keys()
        if missing:
            raise ScenarioError(
                f"{scenario.name}: trucks not in this fleet: {', '.join(sorted(missing))}")
        self._commands.put(lambda now: self.schedule(scenario, now))

    def status(self) -> dict[str, dict[str, Any]]:
        return self._snapshot

    # ------------------------------------------------------------------ main thread

    def schedule(self, scenario: Scenario, base: datetime) -> None:
        log.info("scenario %s: %d steps", scenario.name, len(scenario.steps))
        self._record(base, "-", "scenario_start", scenario=scenario.name)
        for step in scenario.steps:
            due = base + timedelta(seconds=step.at_s)
            heapq.heappush(self._due, (due, next(self._order), step))

    def apply(self, now: datetime) -> None:
        """Run queued commands and every scenario step that is due at sim time `now`."""
        while True:
            try:
                self._commands.get_nowait()(now)
            except queue.Empty:
                break
        while self._due and self._due[0][0] <= now:
            self._run(heapq.heappop(self._due)[2], now)

    def refresh(self) -> None:
        """Publish a read-only copy of fleet state for the API thread."""
        self._snapshot = {
            tid: {"modem": "online" if m.truck.modem.online else "offline",
                  "connected": m.uplink.connected,
                  "faults": [a.fault.value for a in m.truck.faults],
                  "backlog": m.buffer.depth()}
            for tid, m in self._members.items()}

    def _run(self, step: Step, now: datetime) -> None:
        if step.action == "park":
            self._members[step.truck].truck.park()
            self._record(now, step.truck, "parked")
        elif step.action == "drive":
            self._members[step.truck].truck.drive()
            self._record(now, step.truck, "driving")
        elif step.action == "modem":
            self._set_modem(step.truck, step.state == "online", now)
        elif step.action == "fault":
            assert step.fault is not None
            self._inject(step.truck, step.fault, step.duration_s, now)

    def _set_modem(self, truck_id: str, online: bool, now: datetime) -> None:
        member = self._members[truck_id]
        if member.truck.modem.online == online:
            return
        assert self._link is not None
        member.truck.modem.online = online
        (self._link.modem_on if online else self._link.modem_off)(member)
        self._record(now, truck_id, "outage_end" if online else "outage_start")
        log.info("%s: modem %s", truck_id, "online" if online else "offline")

    def _inject(self, truck_id: str, fault: FaultType, duration_s: float,
                now: datetime) -> None:
        self._members[truck_id].truck.inject(fault, duration_s)
        self._record(now, truck_id, "fault_start", fault=fault.value, duration_s=duration_s)
        log.info("%s: fault %s for %.0f s", truck_id, fault.value, duration_s)

    def _record(self, now: datetime, truck_id: str, kind: str, **data: Any) -> None:
        if self._truth is not None:
            self._truth.record(now, truck_id, kind, **data)
