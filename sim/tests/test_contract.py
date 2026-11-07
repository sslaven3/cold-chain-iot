"""Payloads the simulator builds must validate against the shared JSON Schemas."""

import json
import random
from datetime import UTC, datetime, timedelta
from pathlib import Path

import jsonschema
import pytest

from truck_sim import payload
from truck_sim.ambient import SyntheticAmbient
from truck_sim.faults import FaultType
from truck_sim.truck import Truck

CONTRACTS = Path(__file__).resolve().parents[2] / "contracts"


def _schema(name: str) -> dict:
    return json.loads((CONTRACTS / name).read_text(encoding="utf-8"))


def _validate(instance: dict, schema_name: str) -> None:
    schema = _schema(schema_name)
    jsonschema.Draft202012Validator(
        schema, format_checker=jsonschema.Draft202012Validator.FORMAT_CHECKER
    ).validate(instance)


def test_telemetry_with_a_failed_probe_and_no_signal_matches_schema() -> None:
    truck = Truck("TRK-01", SyntheticAmbient(seed=1), random.Random(1), boot_id="b")
    truck.inject(FaultType.PROBE_FAILURE, 600)
    truck.modem.online = False
    at = datetime(2026, 7, 12, 18, 0, tzinfo=UTC)
    reading = truck.sample(at, timedelta(seconds=10))
    assert reading["cargo_temp_c"][-1] is None
    assert reading["rssi_dbm"] is None
    _validate(reading, "telemetry.schema.json")


@pytest.mark.parametrize("name", ["telemetry", "event", "status"])
def test_examples_match_schemas(name: str) -> None:
    example = json.loads((CONTRACTS / "examples" / f"{name}.example.json").read_text())
    _validate(example, f"{name}.schema.json")


def test_truck_sample_matches_telemetry_schema() -> None:
    truck = Truck("TRK-01", SyntheticAmbient(seed=1), random.Random(1))
    msg = truck.sample(datetime(2026, 7, 12, 18, 0, tzinfo=UTC), timedelta(seconds=10))
    _validate(msg, "telemetry.schema.json")
    assert msg["seq"] == 1


def test_truck_step_messages_match_schemas() -> None:
    truck = Truck("TRK-02", SyntheticAmbient(seed=2), random.Random(2), start_city="Elkins")
    t = datetime(2026, 7, 12, 18, 0, tzinfo=UTC)
    kind, boot = truck.boot(t)
    _validate(boot, "event.schema.json")
    for i in range(1, 1500):
        for kind, msg in truck.step(t + timedelta(seconds=10 * i), timedelta(seconds=10)):
            _validate(msg, "telemetry.schema.json" if kind == "telemetry" else "event.schema.json")


def test_status_payload_matches_schema() -> None:
    msg = payload.status(truck_id="TRK-01", state="online", boot_id="ab12",
                         at=datetime(2026, 7, 12, tzinfo=UTC))
    _validate(msg, "status.schema.json")
