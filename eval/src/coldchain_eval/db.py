"""Database access for evaluation runs (psycopg 3).

The harness writes only its own shipments (ids start with EVAL-), one per run, so the
processor links the run's readings to a shipment and checks them for excursions. Readings
are append-only and stay; every run gets its own day in 2025, so runs never share a
shipment window, even across batches.

Connection string: EVAL_DATABASE_URL, e.g. postgresql://coldchain:...@127.0.0.1:5432/coldchain
"""

from __future__ import annotations

import os
from datetime import UTC, datetime, timedelta

import psycopg

from .score import StoredExcursion, StoredReading

SHIPMENT_PREFIX = "EVAL-"
FIRST_DAY = datetime(2025, 1, 1, tzinfo=UTC)
# Evaluation runs use simulated dates before this, far from live and seed data.
EVAL_DATES_END = datetime(2026, 1, 1, tzinfo=UTC)


def connect() -> psycopg.Connection:
    url = os.environ.get("EVAL_DATABASE_URL")
    if not url:
        raise SystemExit("Set EVAL_DATABASE_URL to the coldchain database.")
    return psycopg.connect(url, autocommit=True)


def next_free_day(conn: psycopg.Connection) -> datetime:
    """The day after the latest evaluation reading, so a new batch never overlaps an old one."""
    row = conn.execute(
        "SELECT max(event_time) FROM readings WHERE event_time >= %s AND event_time < %s",
        (FIRST_DAY, EVAL_DATES_END)).fetchone()
    latest = row[0] if row else None
    if latest is None:
        return FIRST_DAY
    day = latest.astimezone(UTC).replace(hour=0, minute=0, second=0, microsecond=0)
    return day + timedelta(days=1)


def insert_shipment(conn: psycopg.Connection, shipment_id: str, truck_id: str,
                    start: datetime, end: datetime, description: str) -> None:
    conn.execute(
        """
        INSERT INTO shipments (shipment_id, batch_id, beer_name, brewer, container_type,
                               profile_id, carrier_id, truck_id, origin_name, destination_name,
                               departed_at, arrived_at)
        SELECT %(id)s, %(id)s, 'Evaluation run', %(desc)s, 'can', 'can-std', t.carrier_id,
               t.truck_id, 'Evaluation', 'Evaluation', %(start)s, %(end)s
        FROM trucks t WHERE t.truck_id = %(truck)s
        """,
        {"id": shipment_id, "desc": description, "start": start, "end": end,
         "truck": truck_id})


def limits(conn: psycopg.Connection, shipment_id: str) -> tuple[float, float]:
    row = conn.execute(
        """SELECT p.min_temp_c, p.max_temp_c FROM shipments s
           JOIN product_profiles p ON p.profile_id = s.profile_id
           WHERE s.shipment_id = %s""", (shipment_id,)).fetchone()
    if row is None:
        raise SystemExit(f"no shipment {shipment_id}")
    return float(row[0]), float(row[1])


def stored_readings(conn: psycopg.Connection, boot_ids: list[str]) -> list[StoredReading]:
    rows = conn.execute(
        "SELECT truck_id, boot_id, seq, buffered FROM readings WHERE boot_id = ANY(%s)",
        (boot_ids,)).fetchall()
    return [StoredReading(*r) for r in rows]


def stored_excursions(conn: psycopg.Connection, shipment_id: str) -> list[StoredExcursion]:
    rows = conn.execute(
        """SELECT excursion_type, started_at, ended_at, detected_at, detection
           FROM excursions WHERE shipment_id = %s ORDER BY started_at""",
        (shipment_id,)).fetchall()
    return [StoredExcursion(*r) for r in rows]


def cleanup(conn: psycopg.Connection) -> tuple[int, int]:
    """Delete evaluation excursions and shipments. Their readings stay (append-only)."""
    like = SHIPMENT_PREFIX + "%"
    exc = conn.execute("DELETE FROM excursions WHERE shipment_id LIKE %s", (like,)).rowcount
    shp = conn.execute("DELETE FROM shipments WHERE shipment_id LIKE %s", (like,)).rowcount
    return exc, shp
