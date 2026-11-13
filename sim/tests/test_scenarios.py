"""Weather profiles, faults, and scripted scenarios, without a broker."""

import random
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from pathlib import Path
from types import SimpleNamespace

import pytest

from truck_sim import scenario as scenario_mod
from truck_sim.ambient import PROFILES, make_provider
from truck_sim.control import FleetControl, Link
from truck_sim.faults import FaultType
from truck_sim.ground_truth import GroundTruthLog
from truck_sim.movement import Mover, MoveState
from truck_sim.truck import Truck

SCENARIOS = Path(__file__).resolve().parents[1] / "scenarios"
HEAT_LIMIT_C, FREEZE_LIMIT_C = 29.4, 0.0   # product_profiles, V002
DT = timedelta(seconds=60)
T0 = datetime(2026, 5, 12, 14, 0, tzinfo=UTC)


def _truck(profile: str = "mild_day", seed: int = 1, truck_id: str = "TRK-01") -> Truck:
    return Truck(truck_id, make_provider("synthetic", seed, profile), random.Random(seed),
                 boot_id="b")


def _run(truck: Truck, start: datetime, minutes: int) -> list[dict]:
    """Step a truck one simulated minute at a time; returns its telemetry."""
    out = []
    for i in range(minutes):
        out += [m for kind, m in truck.step(start + i * DT, DT) if kind == "telemetry"]
    return out


def _probes(reading: dict) -> list[float]:
    return [t for t in reading["cargo_temp_c"] if t is not None]


@pytest.mark.parametrize("seed", range(6))
def test_mild_day_keeps_cargo_inside_its_limits_for_days(seed: int) -> None:
    temps = [t for r in _run(_truck(seed=seed), T0, 5 * 24 * 60) for t in _probes(r)]
    assert FREEZE_LIMIT_C < min(temps)
    assert max(temps) < HEAT_LIMIT_C


def test_unknown_profile_is_rejected() -> None:
    with pytest.raises(ValueError, match="AMBIENT_PROFILE"):
        make_provider("synthetic", 1, "tropical")


@pytest.mark.parametrize("name", PROFILES)
def test_profiles_stay_near_their_daily_range(name: str) -> None:
    low, high = PROFILES[name]
    ambient = make_provider("synthetic", 1, name)
    temps = [ambient.sample(T0 + timedelta(minutes=m), 39.0, -80.0).temp_c
             for m in range(24 * 60)]
    assert low - 1.5 < min(temps) < low + 1.5
    assert high - 1.5 < max(temps) < high + 1.5


def test_door_fault_sends_one_open_and_one_close_event() -> None:
    truck = _truck()
    truck.park()
    truck.inject(FaultType.DOOR_LEFT_OPEN, 300)
    events = []
    for i in range(10):
        events += [m["type"] for kind, m in truck.step(T0 + i * DT, DT) if kind == "events"]
    assert events == ["door_open", "door_close"]
    assert truck.pop_ended_faults() == [FaultType.DOOR_LEFT_OPEN]


def test_probe_failure_nulls_one_probe_then_recovers() -> None:
    truck = _truck()
    truck.inject(FaultType.PROBE_FAILURE, 180)
    readings = _run(truck, T0, 4)
    assert readings[0]["cargo_temp_c"][-1] is None
    assert readings[0]["cargo_temp_c"][0] is not None
    assert readings[-1]["cargo_temp_c"][-1] is not None


def test_shock_fault_exceeds_every_product_limit() -> None:
    truck = _truck()
    truck.inject(FaultType.ROUGH_HANDLING, 600)
    assert _run(truck, T0, 1)[0]["shock_g"] > 10.0


def test_freeze_fault_reports_the_cold_ambient() -> None:
    truck = _truck()
    truck.inject(FaultType.FREEZE, 600)
    assert _run(truck, T0, 1)[0]["ambient_temp_c"] <= -15.0


def test_parked_truck_stays_put_until_released() -> None:
    mover = Mover(random.Random(1), "Elkins", timer_s=0.0)
    mover.advance(10)
    mover.advance(10)
    assert mover.speed_kph > 0.0
    assert mover.park() == []
    position = (mover.lat, mover.lon)
    for _ in range(100):
        mover.advance(10)
    assert (mover.lat, mover.lon) == position
    assert mover.parked
    mover.drive()
    mover.advance(10)
    mover.advance(10)
    assert (mover.lat, mover.lon) != position


def test_parking_during_unloading_closes_the_door() -> None:
    mover = Mover(random.Random(1), "Elkins", state=MoveState.UNLOADING)
    assert mover.park() == ["door_close"]
    assert not mover.door_open


# ------------------------------------------------------------------- scenario files


@pytest.mark.parametrize("name", scenario_mod.available(SCENARIOS))
def test_scenario_files_load_and_every_step_is_in_range(name: str) -> None:
    s = scenario_mod.load(name, SCENARIOS)
    assert s.steps
    assert s.expect
    assert all(0 <= step.at_s < s.duration_s for step in s.steps)


def test_every_scenario_is_listed() -> None:
    assert len(scenario_mod.available(SCENARIOS)) >= 3


@pytest.mark.parametrize("bad", ["../secrets", "NoSuch", "missing_one"])
def test_bad_scenario_names_are_rejected(bad: str) -> None:
    with pytest.raises(scenario_mod.ScenarioError):
        scenario_mod.load(bad, SCENARIOS)


@dataclass
class Member:
    truck: Truck
    uplink: SimpleNamespace
    buffer: SimpleNamespace


@dataclass
class Harness:
    control: FleetControl
    truth: GroundTruthLog
    calls: list[tuple[str, str]]


@pytest.fixture
def harness(tmp_path):
    made: list[GroundTruthLog] = []

    def build(truck: Truck) -> Harness:
        calls: list[tuple[str, str]] = []
        member = Member(truck, SimpleNamespace(connected=True),
                        SimpleNamespace(depth=lambda: 0))
        control = FleetControl(str(SCENARIOS))
        truth = GroundTruthLog(tmp_path, "t")
        made.append(truth)
        link = Link(lambda m: calls.append(("off", m.truck.truck_id)),
                    lambda m: calls.append(("on", m.truck.truck_id)))
        control.attach({truck.truck_id: member}, SimpleNamespace(), truth, link)
        return Harness(control, truth, calls)

    yield build
    for truth in made:
        truth.close()


def _replay(truck: Truck, control: FleetControl, s: scenario_mod.Scenario) -> list[dict]:
    """Run a scenario through control, as the main loop would."""
    control.schedule(s, s.start)
    out = []
    for i in range(int(s.duration_s // 60)):
        now = s.start + i * DT
        control.apply(now)
        out += [m for kind, m in truck.step(now, DT) if kind == "telemetry"]
    return out


def test_heat_soak_scenario_crosses_the_heat_limit_while_offline(harness) -> None:
    s = scenario_mod.load("heat_soak_during_outage", SCENARIOS)
    truck = _truck(s.profile, s.seed, "TRK-07")
    h = harness(truck)
    readings = _replay(truck, h.control, s)
    offline = [r for r in readings if r["rssi_dbm"] is None]
    assert h.calls == [("off", "TRK-07"), ("on", "TRK-07")]
    assert max(max(_probes(r)) for r in offline) > HEAT_LIMIT_C
    assert max(max(_probes(r)) for r in readings[:30]) < HEAT_LIMIT_C


def test_freeze_scenario_crosses_the_freeze_limit_while_offline(harness) -> None:
    s = scenario_mod.load("freeze_during_outage", SCENARIOS)
    truck = _truck(s.profile, s.seed, "TRK-03")
    h = harness(truck)
    offline = [r for r in _replay(truck, h.control, s) if r["rssi_dbm"] is None]
    assert min(min(_probes(r)) for r in offline) < FREEZE_LIMIT_C


def test_ground_truth_records_outage_and_fault_steps(harness) -> None:
    s = scenario_mod.load("heat_soak_during_outage", SCENARIOS)
    truck = _truck(s.profile, s.seed, "TRK-07")
    h = harness(truck)
    _replay(truck, h.control, s)
    text = h.truth.path.read_text(encoding="utf-8")
    for kind in ("scenario_start", "parked", "outage_start", "fault_start", "outage_end",
                 "driving"):
        assert f'"kind": "{kind}"' in text


def test_repeated_modem_command_changes_nothing(harness) -> None:
    truck = _truck()
    h = harness(truck)
    h.control.request_modem(truck.truck_id, False)
    h.control.request_modem(truck.truck_id, False)
    h.control.apply(T0)
    assert h.calls == [("off", "TRK-01")]


def test_scenario_for_a_missing_truck_is_refused(harness) -> None:
    h = harness(_truck())
    s = scenario_mod.load("one_truck_outage", SCENARIOS)
    with pytest.raises(scenario_mod.ScenarioError, match="TRK-04"):
        h.control.request_scenario(s)


@pytest.mark.parametrize(("name", "target", "crossed"), [
    ("heat_soak_during_outage", "TRK-07", lambda t: max(t) > HEAT_LIMIT_C),
    ("freeze_during_outage", "TRK-03", lambda t: min(t) < FREEZE_LIMIT_C),
])
def test_only_the_target_truck_crosses_a_limit_during_its_outage(name, target, crossed) -> None:
    """If the weather alone caused excursions, scoring couldn't tell what the fault did."""
    s = scenario_mod.load(name, SCENARIOS)
    rng = random.Random(s.seed)   # seeded as in runner.run()
    ambient = make_provider("synthetic", s.seed, s.profile)
    fleet = [Truck(f"TRK-{n:02d}", ambient, random.Random(rng.random())) for n in range(1, 13)]
    by_id = {t.truck_id: t for t in fleet}
    steps = list(s.steps)
    step_dt = timedelta(seconds=10)
    hits: list[tuple[str, bool]] = []
    for tick in range(int(s.duration_s // 10)):
        while steps and steps[0].at_s <= tick * 10:
            step = steps.pop(0)
            truck = by_id[step.truck]
            if step.action == "park":
                truck.park()
            elif step.action == "drive":
                truck.drive()
            elif step.action == "fault":
                truck.inject(step.fault, step.duration_s)
            else:
                truck.modem.online = step.state == "online"
        for truck in fleet:
            for kind, m in truck.step(s.start + tick * step_dt, step_dt):
                if kind == "telemetry" and crossed(_probes(m)):
                    hits.append((truck.truck_id, m["rssi_dbm"] is None))
    assert {tid for tid, _ in hits} == {target}
    assert hits[0][1], "first crossing should happen while the truck is offline"


@pytest.mark.parametrize(("profile", "start", "crossed"), [
    ("summer_heat", T0, lambda t: max(t) > HEAT_LIMIT_C),
    ("winter_freeze", T0, lambda t: min(t) < FREEZE_LIMIT_C),
])
def test_hot_and_cold_profiles_can_push_cargo_past_a_limit(profile, start, crossed) -> None:
    readings = _run(_truck(profile), start, 3 * 24 * 60)
    assert any(crossed(_probes(r)) for r in readings)
