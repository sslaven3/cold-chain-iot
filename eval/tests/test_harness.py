"""Scenario planning, ground-truth excursions and run scoring, without a database."""

import json
from datetime import UTC, datetime, timedelta

from coldchain_eval.modes import Case, Mode, RunSpec, matrix
from coldchain_eval.scenarios import (
    EVAL_TRUCK,
    FAULT_AT_MIN,
    FREEZE_LEAD_MIN,
    FREEZE_MIN,
    plan_run,
    run_name,
)
from coldchain_eval.score import StoredExcursion, StoredReading, score
from coldchain_eval.truth import Sample, excursions, load

DAY = datetime(2025, 1, 1, tzinfo=UTC)
T0 = DAY.replace(hour=18)
LIMITS = (0.0, 29.4)


def _spec(mode=Mode.B, outage=15, offset=-5) -> RunSpec:
    return RunSpec(mode, outage, offset, 12, 560)


def _samples(temps, truck=EVAL_TRUCK, boot="b1", start=T0, step_s=10):
    return [Sample(truck, boot, i, start + timedelta(seconds=i * step_s),
                   start + timedelta(seconds=i * step_s / 30), (t, t - 0.5))
            for i, t in enumerate(temps)]


def test_run_name_is_a_valid_scenario_name() -> None:
    assert run_name("20261117t1500", 3, _spec(Mode.A, 5, -5)) == \
        "eval_20261117t1500_03_a_o5_fm5"


def test_plan_orders_steps_and_covers_outage_and_fault() -> None:
    p = plan_run("b", 1, _spec(outage=60, offset=5), DAY)
    steps = p.scenario["steps"]
    assert [s["at_min"] for s in steps] == sorted(s["at_min"] for s in steps)
    assert p.start == T0
    # excursion expected at 10 + 65 = 75; offset +5 puts the outage at 70 to 130
    modem = [(s["at_min"], s["state"]) for s in steps if s["action"] == "modem"]
    assert modem == [(70, "offline"), (130, "online")]
    assert p.duration_min == 160                 # 30 min after the outage ends
    assert p.end == T0 + timedelta(minutes=160)
    json.dumps(p.scenario)  # must serialize for the simulator


def test_freeze_case_puts_the_whole_excursion_inside_the_outage() -> None:
    spec = RunSpec(Mode.A, 60, 9, 12, 560, Case.FREEZE)
    p = plan_run("b", 1, spec, DAY)
    steps = p.scenario["steps"]
    assert p.name == "eval_b_01_a_o60_fp9_frz"
    assert p.scenario["ambient"]["profile"] == "mild_day"
    fault = next(s for s in steps if s["action"] == "fault")
    assert (fault["fault"], fault["at_min"], fault["duration_min"]) == ("freeze", 10, 45)
    modem = [(s["at_min"], s["state"]) for s in steps if s["action"] == "modem"]
    assert modem == [(30, "offline"), (90, "online")]
    # Measured with the simulator's thermal model: below 0 °C from about 39 to 65 min.
    # Both ends must fall inside the outage, with room for the noise near 0 °C.
    excursion_start = FAULT_AT_MIN + FREEZE_LEAD_MIN
    excursion_end = FAULT_AT_MIN + FREEZE_MIN + 10
    assert modem[0][0] + 5 <= excursion_start and excursion_end + 15 <= modem[1][0]
    assert p.duration_min == 120
    json.dumps(p.scenario)


def test_freeze_matrix_is_one_a_b_pair_and_heat_is_unchanged() -> None:
    assert matrix(case=Case.FREEZE) == [
        RunSpec(Mode.A, 60, 9, 12, 560, Case.FREEZE),
        RunSpec(Mode.B, 60, 9, 12, 560, Case.FREEZE),
    ]
    heat = matrix()
    assert len(heat) == 24 and all(r.case is Case.HEAT for r in heat)


def test_true_excursion_spans_consecutive_hot_samples() -> None:
    s = _samples([25, 30, 31, 30, 28, 27])
    (e,) = excursions(s, *LIMITS)
    assert e.excursion_type == "heat"
    assert e.start == s[1].sim_time and e.end == s[3].sim_time
    assert e.start_wall == s[1].wall_time


def test_missing_probes_do_not_end_a_true_excursion() -> None:
    s = _samples([30, 30, 30])
    s[1] = Sample(*list(s[1].__dict__.values())[:5], (None, None))
    assert len(excursions(s, *LIMITS)) == 1


def _stored(samples, keep=lambda s: True, buffered=lambda s: False):
    return [StoredReading(s.truck_id, s.boot_id, s.seq, buffered(s)) for s in samples if keep(s)]


def test_score_perfect_run() -> None:
    s = _samples([25] * 10 + [30] * 20 + [25] * 10)
    first_hot = s[10]
    found = [StoredExcursion("heat", first_hot.sim_time, s[29].sim_time,
                             first_hot.wall_time + timedelta(seconds=15), "live")]
    r = score(samples=s, stored=_stored(s), found=found, truck_id=EVAL_TRUCK,
              window=(T0, T0 + timedelta(hours=1)), limits=LIMITS, sim_speed=30,
              outage_start=first_hot.sim_time + timedelta(minutes=5))
    assert r["lost_pct"] == 0 and r["duplicates_stored"] == 0
    assert r["excursions"][0]["start_vs_outage_min"] == -5.0
    assert r["recall"] == 1.0
    (e,) = r["excursions"]
    assert e["detected"] and e["detection"] == "live"
    assert e["delay_sim_min"] == 7.5        # 15 s wall at 30x
    assert e["start_error_min"] == 0.0


def test_score_mode_a_style_loss() -> None:
    s = _samples([25] * 10 + [30] * 20 + [25] * 10)
    lost = set(range(5, 20))                 # outage swallows the start of the excursion
    stored = _stored(s, keep=lambda x: x.seq not in lost)
    found = [StoredExcursion("heat", s[20].sim_time, s[29].sim_time,
                             s[20].wall_time + timedelta(seconds=15), "live")]
    r = score(samples=s, stored=stored, found=found, truck_id=EVAL_TRUCK,
              window=(T0, T0 + timedelta(hours=1)), limits=LIMITS, sim_speed=30)
    assert r["truck_lost_pct"] == 37.5
    (e,) = r["excursions"]
    assert e["detected"]
    assert e["start_error_min"] == 1.7     # 10 samples (100 s) late


def test_score_missed_excursion_and_stored_duplicate() -> None:
    s = _samples([30] * 5)
    stored = _stored(s) + _stored(s[:1])
    r = score(samples=s, stored=stored, found=[], truck_id=EVAL_TRUCK,
              window=(T0, T0 + timedelta(hours=1)), limits=LIMITS, sim_speed=30)
    assert r["recall"] == 0.0 and r["duplicates_stored"] == 1
    assert r["excursions"][0]["delay_sim_min"] is None


def test_load_reads_samples_and_run_start(tmp_path) -> None:
    path = tmp_path / "ground_truth.jsonl"
    lines = [
        {"sim_time": "2025-01-01T18:00:00Z", "wall_time": "2026-11-17T15:00:00.5Z",
         "truck_id": "-", "kind": "run_start", "uplink_mode": "A", "sim_speed": 30},
        {"sim_time": "2025-01-01T18:00:00Z", "wall_time": "2026-11-17T15:00:00.6Z",
         "truck_id": EVAL_TRUCK, "kind": "sample", "boot_id": "b1", "seq": 1,
         "cargo_temp_c": [20.0, None], "ambient_temp_c": 25.0, "door_open": False,
         "speed_kph": 0.0},
        {"sim_time": "2025-01-01T18:10:00Z", "wall_time": "2026-11-17T15:00:20Z",
         "truck_id": EVAL_TRUCK, "kind": "outage_start"},
        {"sim_time": "2025-01-01T18:25:00Z", "wall_time": "2026-11-17T15:00:50Z",
         "truck_id": EVAL_TRUCK, "kind": "outage_end"},
    ]
    path.write_text("\n".join(json.dumps(x) for x in lines) + "\n")
    t = load(path)
    assert t.run_start["uplink_mode"] == "A"
    (s,) = t.samples
    assert s.cargo_temp_c == (20.0, None) and s.sim_time == T0
    assert t.outages == [(EVAL_TRUCK, T0 + timedelta(minutes=10), T0 + timedelta(minutes=25))]


def test_demo_defaults_are_the_matrix_case_that_tests_replay() -> None:
    """coldchain-eval demo (scripts/demo.sh) runs B, 60 min outage, excursion +5 min in."""
    import sys
    from unittest import mock

    from coldchain_eval import cli
    from coldchain_eval.modes import matrix
    from coldchain_eval.runner import shipment_id_for

    with mock.patch.object(sys, "argv", ["coldchain-eval", "demo"]), \
         mock.patch("coldchain_eval.runner.run_batch") as run_batch:
        cli.main()
    (specs, speed), kwargs = run_batch.call_args
    assert specs == [RunSpec(Mode.B, 60, 5, 12, 560)]
    assert specs[0] in matrix()
    assert speed == 60 and kwargs == {"quiet": True}
    p = plan_run("20261125t2300", 1, specs[0], DAY)
    assert shipment_id_for(p.name) == "EVAL-20261125T2300_01_B_O60_FP5"
