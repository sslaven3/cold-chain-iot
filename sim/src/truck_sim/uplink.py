"""Buffer-first MQTT uplink for one truck (paho-mqtt v2, MQTT 5, QoS 1).

Every message is written to the store-and-forward buffer before anything else. pump()
publishes the oldest unacknowledged messages while connected, and a message leaves the
buffer only when the broker's PUBACK arrives. A dropped connection, a broker restart or
a container restart therefore loses nothing; at worst a message is sent twice, which the
cloud's idempotency key absorbs.

A dropped link can take up to a keepalive to show up as a disconnect. PUBACKs normally
take milliseconds, so pump() treats one overdue PUBACK as a stalled link and stops handing
messages to paho. What paho already holds can't be changed, but everything sampled after
the stall stays in the buffer and goes out correctly marked buffered=True.

Mode A (evaluation only) keeps the same path but no backlog: a reading that isn't
published on the first pump after it was sampled is deleted from the buffer and counted in
`dropped`. QoS 1 stays on in both modes, so the buffer is the only difference measured.

Threading: paho callbacks run on paho's network thread. They only touch in-memory state
under a lock and hand PUBACKs to the main thread through a queue, so SQLite is used from
the main thread only. The main thread never holds that lock while calling into paho:
paho holds its own locks while running callbacks, so doing so deadlocks (found in the
first end-to-end outage test).
"""

from __future__ import annotations

import json
import logging
import queue
import ssl
import threading
import time
from datetime import datetime
from typing import Any, Protocol

import paho.mqtt.client as mqtt
from paho.mqtt.packettypes import PacketTypes
from paho.mqtt.reasoncodes import ReasonCode

from . import payload
from .buffer import StoreAndForwardBuffer
from .config import SimConfig

log = logging.getLogger(__name__)

Key = tuple[str, int]  # (boot_id, seq)


class PublishResult(Protocol):
    rc: int
    mid: int


class MqttClientLike(Protocol):
    """The slice of paho.mqtt.client.Client the uplink uses (lets tests use a fake)."""

    def publish(self, topic: str, payload: str, qos: int = 0,
                retain: bool = False) -> PublishResult: ...


class Uplink:
    def __init__(self, truck_id: str, buffer: StoreAndForwardBuffer,
                 max_inflight: int = 100, resend_after_s: float = 60.0,
                 stall_after_s: float = 5.0, mode: str = "B") -> None:
        if mode not in ("A", "B"):
            raise ValueError(f"uplink mode must be A or B, not {mode!r}")
        self.truck_id = truck_id
        self.mode = mode
        self.buffer = buffer
        self.max_inflight = max_inflight
        # Safety net only: paho re-sends unacknowledged messages itself after a reconnect
        # (same message id, so the PUBACK still matches). If a message is still unacked
        # this long after it was sent or after the last reconnect, we send it again.
        self.resend_after_s = resend_after_s
        self.stall_after_s = stall_after_s
        self.client: MqttClientLike | None = None
        self.boot_id: str | None = None   # included in status messages
        self.connected = False
        self.published = 0                 # messages handed to the client (incl. resends)
        self.acked = 0
        self.dropped = 0                   # Mode A: readings never sent
        # Lock order: paho calls our callbacks while holding its own internal locks, so
        # _lock must never be held while calling into the paho client (deadlock).
        self._lock = threading.Lock()
        self._inflight: dict[int, Key] = {}  # paho mid -> buffer key, awaiting PUBACK
        self._sending: dict[Key, float] = {} # published, no PUBACK yet -> monotonic since
        self._acking: set[Key] = set()       # PUBACK received, not yet deleted from buffer
        self._early: dict[int, float] = {}   # PUBACKs for mids not (yet) in _inflight
        self._fresh: set[Key] = set()        # enqueued since the last pump
        self._acks: queue.SimpleQueue[Key] = queue.SimpleQueue()

    # ------------------------------------------------------------------ main thread

    def enqueue(self, topic: str, message: dict[str, Any]) -> None:
        self.buffer.put(topic, message)
        self._fresh.add((message["boot_id"], message["seq"]))

    def pump(self, now: datetime) -> int:
        """Apply PUBACKs, then publish the backlog oldest-first.

        `now` is the device clock and becomes sent_time. A message is buffered=True when it
        did not go out on the first pump after it was sampled, i.e. it waited in the buffer.
        """
        fresh, self._fresh = self._fresh, set()
        self._apply_acks()
        sent_keys: set[Key] = set()
        try:
            return self._publish(now, fresh, sent_keys)
        finally:
            if self.mode == "A":
                self._drop(fresh - sent_keys)

    def _drop(self, keys: set[Key]) -> None:
        """Mode A: delete readings that missed their one chance to go out."""
        for key in keys:
            self.buffer.ack(*key)
        self.dropped += len(keys)

    def _publish(self, now: datetime, fresh: set[Key], sent_keys: set[Key]) -> int:
        if not self.connected or self.client is None:
            return 0
        with self._lock:
            self._expire_unacked()
            if self._stalled():
                return 0
            room = self.max_inflight - len(self._sending)
            skip = self._sending.keys() | self._acking
        if room <= 0:
            return 0
        now_iso = payload.iso(now)
        depth = self.buffer.depth()
        sent = 0
        # TODO (Nov 4): live-first replay policy (Mode B2) alongside FIFO.
        for boot_id, seq, topic, msg in self.buffer.oldest(room + len(skip)):
            key = (boot_id, seq)
            if key in skip:
                continue
            if sent >= room or not self.connected:
                break
            msg["sent_time"] = now_iso
            msg["buffered"] = key not in fresh
            if "buffer_depth" in msg:
                msg["buffer_depth"] = max(0, depth - sent - 1)
            info = self.client.publish(topic, json.dumps(msg), qos=1)  # never under _lock
            if info.rc != mqtt.MQTT_ERR_SUCCESS:
                break
            with self._lock:
                if self._early.pop(info.mid, None) is not None:
                    # PUBACK beat us here (network thread ran before publish() returned)
                    self._acking.add(key)
                    self._acks.put(key)
                else:
                    self._inflight[info.mid] = key
                    self._sending[key] = time.monotonic()
            sent_keys.add(key)
            sent += 1
        self.published += sent
        return sent

    def _stalled(self) -> bool:
        """True if a PUBACK is overdue, so the link is probably down. Caller holds _lock."""
        cutoff = time.monotonic() - self.stall_after_s
        return any(t <= cutoff for t in self._sending.values())

    def _expire_unacked(self) -> None:
        """Give up waiting on paho for messages unacked too long; pump() re-sends them.

        Caller holds _lock.
        """
        cutoff = time.monotonic() - self.resend_after_s
        stale = {k for k, t in self._sending.items() if t <= cutoff}
        if not stale:
            return
        log.warning("%s: %d message(s) unacknowledged for %.0f s, re-sending",
                    self.truck_id, len(stale), self.resend_after_s)
        for k in stale:
            del self._sending[k]
        for mid in [m for m, k in self._inflight.items() if k in stale]:
            del self._inflight[mid]

    def _apply_acks(self) -> None:
        while True:
            try:
                key = self._acks.get_nowait()
            except queue.Empty:
                break
            self.buffer.ack(*key)
            with self._lock:
                self._acking.discard(key)
            self.acked += 1
        # Unmatched PUBACKs older than this are for status messages or for messages we
        # already gave up on; paho ids only repeat after 65535 publishes, so this is safe.
        cutoff = time.monotonic() - 60
        with self._lock:
            for mid in [m for m, t in self._early.items() if t < cutoff]:
                del self._early[mid]

    @property
    def inflight(self) -> int:
        with self._lock:
            return len(self._sending)

    # --------------------------------------------------------- paho network thread

    def on_connect(self, client: mqtt.Client, userdata: Any, flags: Any,
                   reason_code: Any, properties: Any) -> None:
        if reason_code.is_failure:
            log.warning("%s: connect refused: %s", self.truck_id, reason_code)
            return
        log.info("%s: connected", self.truck_id)
        client.publish(SimConfig.topic(self.truck_id, "status"),
                       self._status("online"), qos=1, retain=True)
        with self._lock:
            self.connected = True
            # paho is about to re-send these with their original ids; restart the clock so
            # the safety net doesn't fire just because the outage was long.
            now = time.monotonic()
            for k in self._sending:
                self._sending[k] = now

    def on_disconnect(self, client: mqtt.Client, userdata: Any, flags: Any,
                      reason_code: Any, properties: Any) -> None:
        # Keep _inflight/_sending: paho re-sends unacknowledged messages after reconnecting
        # and their PUBACKs must still match. Clearing them here made both paho and us
        # re-send, i.e. a duplicate for every message in flight when the link dropped.
        with self._lock:
            self.connected = False
        log.info("%s: disconnected (%s)", self.truck_id, reason_code)

    def on_publish(self, client: mqtt.Client, userdata: Any, mid: int,
                   reason_code: Any, properties: Any) -> None:
        with self._lock:
            key = self._inflight.pop(mid, None)
            if key is None:
                # publish() hasn't returned yet in the main thread, or this is a status
                # message / a message id from before a reconnect. pump() matches or prunes it.
                if not reason_code.is_failure:
                    self._early[mid] = time.monotonic()
                return
            self._sending.pop(key, None)
            if not reason_code.is_failure:
                # Skipped by pump() until the main thread deletes it from the buffer, so an
                # acknowledged message is never re-sent (even across a reconnect).
                self._acking.add(key)
                self._acks.put(key)
                return
        log.warning("%s: broker rejected seq %s: %s (will retry)", self.truck_id, key[1],
                    reason_code)

    def _status(self, state: str) -> str:
        return json.dumps(payload.status(truck_id=self.truck_id, state=state,
                                         boot_id=self.boot_id, at=None))


def connect(cfg: SimConfig, uplink: Uplink) -> mqtt.Client:
    """Create the paho client for one truck and start connecting in the background."""
    tid = uplink.truck_id
    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=tid,
                         protocol=mqtt.MQTTv5)
    login(client, cfg, tid, cfg.mqtt_truck_password)
    # Last Will: the broker publishes this if the truck vanishes without a clean disconnect.
    client.will_set(SimConfig.topic(tid, "status"), uplink._status("offline"),
                    qos=1, retain=True)
    client.reconnect_delay_set(min_delay=1, max_delay=30)
    client.max_inflight_messages_set(uplink.max_inflight)
    client.on_connect = uplink.on_connect
    client.on_disconnect = uplink.on_disconnect
    client.on_publish = uplink.on_publish
    uplink.client = client
    client.connect_async(cfg.mqtt_host, cfg.mqtt_port, keepalive=cfg.mqtt_keepalive_s)
    client.loop_start()
    return client


def login(client: mqtt.Client, cfg: SimConfig, identity: str, password: str) -> None:
    """Certificate login when cfg.mqtt_tls_dir is set, else username/password.

    With a certificate the username is still the identity: Mosquitto ignores it
    (use_identity_as_username takes the CN) and Event Grid requires it to match the
    client authentication name.
    """
    if not cfg.mqtt_tls_dir:
        client.username_pw_set(identity, password)
        return
    ca, cert, key = cfg.tls_files(identity)
    client.username_pw_set(identity)
    # ca None: verify the broker against the system's trusted roots (Event Grid).
    client.tls_set(ca_certs=ca, certfile=cert, keyfile=key, cert_reqs=ssl.CERT_REQUIRED,
                   tls_version=ssl.PROTOCOL_TLS_CLIENT)


def modem_off(client: mqtt.Client) -> None:
    """Drop one truck's link. The broker publishes its Last Will straight away.

    Reason code 4 is "disconnect with will message". A plain disconnect would suppress the
    will, and the truck would stay `online` for the whole outage. Main thread only.
    """
    client.disconnect(reasoncode=ReasonCode(PacketTypes.DISCONNECT, identifier=4))
    client.loop_stop()


def modem_on(cfg: SimConfig, client: mqtt.Client) -> None:
    """Reconnect after modem_off(). paho re-sends what was in flight. Main thread only."""
    client.connect_async(cfg.mqtt_host, cfg.mqtt_port, keepalive=cfg.mqtt_keepalive_s)
    client.loop_start()


def close(client: mqtt.Client, uplink: Uplink, timeout_s: float = 2.0) -> None:
    """Clean shutdown: publish retained `offline` (a clean disconnect suppresses the LWT)."""
    if uplink.connected:
        info = client.publish(SimConfig.topic(uplink.truck_id, "status"),
                              uplink._status("offline"), qos=1, retain=True)
        try:
            info.wait_for_publish(timeout_s)
        except (RuntimeError, ValueError):
            pass
    client.disconnect()
    client.loop_stop()
