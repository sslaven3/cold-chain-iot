"""Collect scored runs (eval/results/raw/*.json) into one CSV per batch for the report."""

from __future__ import annotations

import csv
import json
from pathlib import Path

COLUMNS = [
    "name", "case", "mode", "outage_min", "failure_offset_min", "speed",
    "truck_readings_expected", "truck_readings_stored", "truck_lost_pct",
    "truck_buffered_stored", "lost_pct", "duplicates_stored",
    "true_excursions", "excursions_detected", "recall", "stored_excursions",
    "first_start_vs_outage_min", "first_detection", "first_delay_sim_min",
    "first_start_error_min",
]


def rows(raw_dir: Path, batch: str = "") -> list[dict]:
    out = []
    for path in sorted(raw_dir.glob(f"*{batch}*.json")):
        r = json.loads(path.read_text())
        first = r["excursions"][0] if r["excursions"] else {}
        out.append({**{k: r.get(k) for k in COLUMNS},
                    "case": r.get("case", "heat"),  # runs scored before the freeze case
                    "first_start_vs_outage_min": first.get("start_vs_outage_min"),
                    "first_detection": first.get("detection"),
                    "first_delay_sim_min": first.get("delay_sim_min"),
                    "first_start_error_min": first.get("start_error_min")})
    return out


def write(raw_dir: Path, out_path: Path, batch: str = "") -> int:
    data = rows(raw_dir, batch)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    with out_path.open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=COLUMNS)
        w.writeheader()
        w.writerows(data)
    return len(data)
