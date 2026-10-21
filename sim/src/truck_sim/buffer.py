"""Store-and-forward buffer (SQLite), one file per truck.

Every sample is written here first and deleted only after the broker acknowledges it
(QoS 1 PUBACK), so a modem outage or a container restart loses nothing.

TODO (Nov 4 sprint): replay policy (FIFO vs. live-first), max size / eviction policy,
and recording evictions in the ground-truth log as lost readings.
"""

from __future__ import annotations

import json
import sqlite3
from pathlib import Path
from typing import Any


class StoreAndForwardBuffer:
    def __init__(self, path: str | Path) -> None:
        Path(path).parent.mkdir(parents=True, exist_ok=True)
        self._db = sqlite3.connect(str(path))
        self._db.execute("PRAGMA journal_mode=WAL")
        self._db.execute(
            """CREATE TABLE IF NOT EXISTS outbox (
                   boot_id TEXT NOT NULL,
                   seq     INTEGER NOT NULL,
                   topic   TEXT NOT NULL,
                   payload TEXT NOT NULL,
                   PRIMARY KEY (boot_id, seq))"""
        )
        self._db.commit()

    def put(self, topic: str, payload: dict[str, Any]) -> None:
        self._db.execute(
            "INSERT OR IGNORE INTO outbox (boot_id, seq, topic, payload) VALUES (?, ?, ?, ?)",
            (payload["boot_id"], payload["seq"], topic, json.dumps(payload)),
        )
        self._db.commit()

    def oldest(self, limit: int) -> list[tuple[str, int, str, dict[str, Any]]]:
        rows = self._db.execute(
            "SELECT boot_id, seq, topic, payload FROM outbox ORDER BY rowid LIMIT ?", (limit,)
        ).fetchall()
        return [(b, s, t, json.loads(p)) for b, s, t, p in rows]

    def ack(self, boot_id: str, seq: int) -> None:
        self._db.execute("DELETE FROM outbox WHERE boot_id = ? AND seq = ?", (boot_id, seq))
        self._db.commit()

    def depth(self) -> int:
        return self._db.execute("SELECT count(*) FROM outbox").fetchone()[0]

    def close(self) -> None:
        self._db.close()
