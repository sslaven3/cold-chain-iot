"""truck-watch: subscribe to every truck topic and report stream health per truck.

A stand-in for the cloud while ingest is being built, and a quick check during demos:
messages received, seq gaps, duplicates, buffered (replayed) messages, worst lateness,
and the retained online/offline status. Optionally validates every payload against
contracts/*.schema.json (needs the `dev` extra for jsonschema).

    truck-watch --seconds 60 --validate
    MQTT_HOST=localhost MQTT_INGEST_PASSWORD=... truck-watch
"""

from __future__ import annotations

import argparse
import json
import os
import threading
import time
from collections import defaultdict
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import Any

import paho.mqtt.client as mqtt

from .config import SimConfig
from .uplink import login

TOPIC = "wvicba/v1/trucks/+/#"
_CONTRACTS = Path(__file__).resolve().parents[3] / "contracts"


@dataclass
class StreamStats:
    seqs: set[int] = field(default_factory=set)
    messages: int = 0
    duplicates: int = 0
    buffered: int = 0
    max_late_s: float = 0.0
    events: int = 0

    @property
    def gaps(self) -> int:
        """Missing seqs between 1 and the highest seen (a boot's seq starts at 1)."""
        return (max(self.seqs) - len(self.seqs)) if self.seqs else 0

    @property
    def gaps_since_first_seen(self) -> int:
        """Missing seqs after the lowest seen, for a watcher started after the simulator."""
        return (max(self.seqs) - min(self.seqs) + 1 - len(self.seqs)) if self.seqs else 0


class Watcher:
    def __init__(self, validate: bool = False, from_first_seen: bool = False) -> None:
        self.from_first_seen = from_first_seen
        self.streams: dict[tuple[str, str], StreamStats] = defaultdict(StreamStats)
        self.status: dict[str, str] = {}
        self.invalid: list[str] = []
        self._lock = threading.Lock()
        self._validators = _load_validators() if validate else None

    def on_message(self, client: Any, userdata: Any, msg: mqtt.MQTTMessage) -> None:
        kind = msg.topic.rsplit("/", 1)[-1]
        try:
            body = json.loads(msg.payload)
        except ValueError:
            with self._lock:
                self.invalid.append(f"{msg.topic}: not JSON")
            return
        if self._validators and kind in self._validators:
            errors = [e.message for e in self._validators[kind].iter_errors(body)]
            if errors:
                with self._lock:
                    self.invalid.append(f"{msg.topic}: {errors[0]}")
        with self._lock:
            if kind == "status":
                self.status[body.get("truck_id", msg.topic)] = body.get("state", "?")
                return
            if kind not in ("telemetry", "events"):
                return
            s = self.streams[(body["truck_id"], body["boot_id"])]
            s.messages += 1
            s.events += kind == "events"
            if body["seq"] in s.seqs:
                s.duplicates += 1
            s.seqs.add(body["seq"])
            if body.get("buffered"):
                s.buffered += 1
            late = (_ts(body["sent_time"]) - _ts(body["event_time"])).total_seconds()
            s.max_late_s = max(s.max_late_s, late)

    def report(self) -> str:
        with self._lock:
            lines = [f"{'truck':8} {'boot':9} {'msgs':>6} {'events':>6} {'max_seq':>7} "
                     f"{'gaps':>5} {'dups':>5} {'buffered':>8} {'max_late':>9}  status"]
            for (tid, boot), s in sorted(self.streams.items()):
                lines.append(
                    f"{tid:8} {boot:9} {s.messages:6} {s.events:6} {max(s.seqs):7} "
                    f"{s.gaps_since_first_seen if self.from_first_seen else s.gaps:5} "
                    f"{s.duplicates:5} {s.buffered:8} {s.max_late_s:8.0f}s  "
                    f"{self.status.get(tid, '-')}")
            for tid in sorted(set(self.status) - {t for t, _ in self.streams}):
                lines.append(f"{tid:8} {'-':9} {'':>6} {'':>6} {'':>7} {'':>5} {'':>5} "
                             f"{'':>8} {'':>9}  {self.status[tid]}")
            if self.invalid:
                lines.append(f"{len(self.invalid)} invalid payload(s), first: {self.invalid[0]}")
            return "\n".join(lines)


def _ts(value: str) -> datetime:
    return datetime.fromisoformat(value.replace("Z", "+00:00"))


def _load_validators() -> dict[str, Any]:
    import jsonschema

    out = {}
    for kind, name in (("telemetry", "telemetry"), ("events", "event"), ("status", "status")):
        schema = json.loads((_CONTRACTS / f"{name}.schema.json").read_text(encoding="utf-8"))
        out[kind] = jsonschema.Draft202012Validator(
            schema, format_checker=jsonschema.Draft202012Validator.FORMAT_CHECKER)
    return out


def subscribe(watcher: Watcher, host: str, port: int, user: str, password: str,
              client_id: str = "truck-watch", tls_dir: str = "") -> mqtt.Client:
    """tls_dir set: log in with <tls_dir>/<user>.crt over TLS instead of the password."""
    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=client_id,
                         protocol=mqtt.MQTTv5)
    login(client, SimConfig(mqtt_tls_dir=tls_dir), user, password)
    client.on_message = watcher.on_message
    client.on_connect = lambda c, *_: c.subscribe(TOPIC, qos=1)
    client.connect(host, port, keepalive=30)
    client.loop_start()
    return client


def main() -> None:
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--host", default=os.environ.get("MQTT_HOST", "localhost"))
    p.add_argument("--port", type=int, default=int(os.environ.get("MQTT_PORT", "1883")))
    p.add_argument("--user", default=os.environ.get("MQTT_INGEST_USER", "cargo-ingest"))
    p.add_argument("--password", default=os.environ.get("MQTT_INGEST_PASSWORD", ""))
    p.add_argument("--tls-dir", default=os.environ.get("MQTT_WATCH_TLS_DIR", ""),
                   help="log in with <dir>/<user>.crt/.key over TLS (port 8883), not a password")
    p.add_argument("--seconds", type=float, default=0, help="stop after N seconds (0 = never)")
    p.add_argument("--every", type=float, default=10, help="report interval in seconds")
    p.add_argument("--validate", action="store_true", help="check payloads against contracts/")
    p.add_argument("--from-first-seen", action="store_true",
                   help="count gaps from the first seq seen, not seq 1 (watcher started late)")
    args = p.parse_args()

    watcher = Watcher(validate=args.validate, from_first_seen=args.from_first_seen)
    client = subscribe(watcher, args.host, args.port, args.user, args.password,
                       tls_dir=args.tls_dir)
    start = time.monotonic()
    try:
        while not args.seconds or time.monotonic() - start < args.seconds:
            time.sleep(min(args.every, args.seconds or args.every))
            print(watcher.report(), end="\n\n", flush=True)
    except KeyboardInterrupt:
        pass
    finally:
        client.disconnect()
        client.loop_stop()


if __name__ == "__main__":
    main()
