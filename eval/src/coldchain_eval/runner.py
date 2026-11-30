"""Execute a batch of runs on the host that runs the Compose stack (the VPS).

For each run: write its scenario, create its EVAL- shipment through the API (api.py),
start a one-off simulator container (`docker compose run truck-sim`) with that scenario
and uplink mode, wait for it to exit, give the processor time to evaluate the last
readings, then score it.

The live demo fleet uses the same truck ids, so it is stopped for the whole batch and
started again afterwards, even if a run fails. Run from the repository root, as a user
that can run `docker compose`. The truck-sim image must include Mode A (rebuild it with
`docker compose build truck-sim` after pulling).
"""

from __future__ import annotations

import contextlib
import json
import subprocess
import time
from dataclasses import asdict
from datetime import UTC, datetime, timedelta
from pathlib import Path
from typing import IO

from . import db
from .api import Api
from .modes import RunSpec
from .scenarios import EVAL_TRUCK, PlannedRun, plan_run

RUNS_DIR = Path("eval/runs")          # scenarios and manifests (gitignored)
RAW_DIR = Path("eval/results/raw")    # one scored JSON per run (gitignored)
SIM_LOGS = Path("sim/logs")           # truck-sim writes ground truth here (bind mount)
CONTAINER_SCENARIOS = "/app/eval-scenarios"
SETTLE_S = 45  # the processor checks every 15 s; wait for at least two passes


def compose(*args: str, timeout: float | None = None, stdout: IO | None = None) -> None:
    subprocess.run(["docker", "compose", *args], check=True, timeout=timeout,
                   stdout=stdout, stderr=subprocess.STDOUT if stdout else None)


def shipment_id_for(name: str) -> str:
    return db.SHIPMENT_PREFIX + name.removeprefix("eval_").upper()


def run_batch(specs: list[RunSpec], speed: float, dry_run: bool = False,
              quiet: bool = False) -> list[str]:
    """quiet sends the simulator's own output to eval/runs/<batch>/<run>.log (live demo)."""
    batch = datetime.now(UTC).strftime("%Y%m%dt%H%M")
    scenario_dir = (RUNS_DIR / batch / "scenarios").resolve()
    scenario_dir.mkdir(parents=True, exist_ok=True)

    api = None if dry_run else Api.from_env()
    with db.connect() if not dry_run else _NoDb() as conn:
        first_day = db.FIRST_DAY if dry_run else db.next_free_day(conn)
        plans = [plan_run(batch, i, spec, first_day + timedelta(days=i))
                 for i, spec in enumerate(specs, start=1)]
        for p in plans:
            (scenario_dir / f"{p.name}.json").write_text(json.dumps(p.scenario, indent=2))
        if dry_run:
            for p in plans:
                print(f"{p.name}: {p.start:%Y-%m-%d %H:%M}Z, {p.duration_min} min "
                      f"(~{p.duration_min * 60 / speed / 60:.1f} min at {speed:g}x)")
            print(f"scenarios written to {scenario_dir}")
            return []

        names: list[str] = []
        compose("stop", "truck-sim")
        try:
            for p in plans:
                log = scenario_dir.parent / f"{p.name}.log" if quiet else None
                _run_one(conn, api, p, scenario_dir, speed, log)
                names.append(p.name)
        finally:
            compose("start", "truck-sim")
    return names


def _run_one(conn, api: Api, p: PlannedRun, scenario_dir: Path, speed: float,
             log: Path | None = None) -> None:
    shipment_id = shipment_id_for(p.name)
    api.create_eval_shipment(shipment_id, EVAL_TRUCK, p.start, p.end, p.scenario["description"])
    print(f"[{datetime.now(UTC):%H:%M:%S}] {p.name}: mode {p.spec.mode}, "
          f"{p.duration_min} sim min at {speed:g}x, shipment {shipment_id}", flush=True)
    if log:
        print(f"  simulator output: {log}", flush=True)
    wall_limit = p.duration_min * 60 / speed + 120
    with log.open("w") if log else contextlib.nullcontext() as out:
        compose("run", "--rm", "--no-deps",
                "-e", f"SIM_SCENARIO={p.name}",
                "-e", f"SCENARIO_DIR={CONTAINER_SCENARIOS}",
                "-e", f"UPLINK_MODE={p.spec.mode}",
                "-e", f"SIM_SPEED={speed:g}",
                "-e", f"NUM_TRUCKS={p.spec.num_trucks}",
                # a fresh, throwaway buffer: never the live fleet's buffer volume
                "-e", "BUFFER_DIR=/tmp/buffers",
                "-v", f"{scenario_dir}:{CONTAINER_SCENARIOS}:ro",
                "truck-sim", timeout=wall_limit, stdout=out)
    time.sleep(SETTLE_S)
    manifest = {
        "name": p.name, "spec": asdict(p.spec), "speed": speed, "shipment_id": shipment_id,
        "truck_id": EVAL_TRUCK, "start": p.start.isoformat(), "end": p.end.isoformat(),
        "truth": str(truth_path(p.name)),
    }
    path = RUNS_DIR / "manifests" / f"{p.name}.json"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(manifest, indent=2))
    score_run(p.name, conn)


def truth_path(name: str) -> Path:
    """truck-sim names the log directory <scenario>-<timestamp>; take the newest."""
    dirs = sorted(SIM_LOGS.glob(f"{name}-*"))
    if not dirs:
        raise SystemExit(f"no ground-truth log for {name} in {SIM_LOGS}")
    return dirs[-1] / "ground_truth.jsonl"


def score_run(name: str, conn=None) -> dict:
    from . import truth
    from .score import score

    manifest = json.loads((RUNS_DIR / "manifests" / f"{name}.json").read_text())
    t = truth.load(manifest["truth"])
    own = conn is None
    conn = conn or db.connect()
    try:
        boots = sorted({s.boot_id for s in t.samples})
        result = score(
            samples=t.samples,
            stored=db.stored_readings(conn, boots),
            found=db.stored_excursions(conn, manifest["shipment_id"]),
            truck_id=manifest["truck_id"],
            window=(datetime.fromisoformat(manifest["start"]),
                    datetime.fromisoformat(manifest["end"])),
            limits=db.limits(conn, manifest["shipment_id"]),
            sim_speed=manifest["speed"],
            outage_start=next((s for truck, s, _ in t.outages
                               if truck == manifest["truck_id"]), None))
    finally:
        if own:
            conn.close()
    result = {"name": name, **manifest["spec"], "speed": manifest["speed"], **result}
    RAW_DIR.mkdir(parents=True, exist_ok=True)
    (RAW_DIR / f"{name}.json").write_text(json.dumps(result, indent=2))
    print(f"  {name}: lost {result['truck_lost_pct']}% on {manifest['truck_id']}, "
          f"duplicates {result['duplicates_stored']}, "
          f"excursions {result['excursions_detected']}/{result['true_excursions']}", flush=True)
    return result


class _NoDb:
    def __enter__(self):
        return None

    def __exit__(self, *exc):
        return False
