"""Buffer-first delivery guarantees, tested against a fake MQTT client."""

import json
import queue
import threading
import time
from datetime import UTC, datetime, timedelta
from types import SimpleNamespace

import pytest

from truck_sim import payload
from truck_sim.buffer import StoreAndForwardBuffer
from truck_sim.uplink import Uplink

OK = SimpleNamespace(is_failure=False)
REFUSED = SimpleNamespace(is_failure=True)
T0 = datetime(2026, 7, 12, 18, 0, tzinfo=UTC)


class FakeClient:
    def __init__(self) -> None:
        self.sent: list[tuple[int, str, dict, bool]] = []
        self._mid = 0

    def publish(self, topic, payload, qos=0, retain=False):
        self._mid += 1
        self.sent.append((self._mid, topic, json.loads(payload), retain))
        return SimpleNamespace(rc=0, mid=self._mid)

    def data(self):
        return [(mid, body) for mid, topic, body, _ in self.sent if not topic.endswith("/status")]


@pytest.fixture
def up(tmp_path):
    u = Uplink("TRK-01", StoreAndForwardBuffer(tmp_path / "b.sqlite"), max_inflight=3)
    u.boot_id = "b1"
    u.client = FakeClient()
    yield u
    u.buffer.close()


def _msg(seq: int, at: datetime) -> dict:
    return payload.event(truck_id="TRK-01", boot_id="b1", seq=seq, event_time=at,
                         shipment_id=None, type="door_open")


def _connect(up: Uplink) -> None:
    up.on_connect(up.client, None, None, OK, None)


def _ack_all(up: Uplink) -> None:
    for mid, _ in up.client.data():
        up.on_publish(up.client, None, mid, OK, None)


def test_nothing_sent_while_offline_but_everything_kept(up) -> None:
    up.enqueue("t", _msg(1, T0))
    assert up.pump(T0) == 0
    assert up.client.sent == []
    assert up.buffer.depth() == 1


def test_connect_publishes_retained_online_status(up) -> None:
    _connect(up)
    mid, topic, body, retain = up.client.sent[0]
    assert topic == "wvicba/v1/trucks/TRK-01/status"
    assert retain and body["state"] == "online" and body["boot_id"] == "b1"


def test_message_leaves_buffer_only_after_puback(up) -> None:
    _connect(up)
    up.enqueue("t", _msg(1, T0))
    assert up.pump(T0) == 1
    assert up.buffer.depth() == 1          # published, not yet acknowledged
    assert up.pump(T0) == 0                # in flight: not sent twice
    _ack_all(up)
    up.pump(T0)
    assert up.buffer.depth() == 0


def test_ack_received_but_not_yet_applied_is_not_resent(up) -> None:
    _connect(up)
    up.enqueue("t", _msg(1, T0))
    up.pump(T0)
    _ack_all(up)                           # PUBACK arrives on the network thread...
    assert up.pump(T0) == 0                # ...the next pump applies it, never re-sends
    assert len(up.client.data()) == 1


def test_reconnect_leaves_resend_to_paho_and_matches_its_puback(up) -> None:
    """paho re-sends unacked messages itself, with the same mid; we must not send a copy."""
    _connect(up)
    up.enqueue("t", _msg(1, T0))
    up.pump(T0)
    (mid, _), = up.client.data()
    up.on_disconnect(up.client, None, None, OK, None)
    _connect(up)
    assert up.pump(T0 + timedelta(minutes=5)) == 0       # no duplicate from us
    up.on_publish(up.client, None, mid, OK, None)        # PUBACK for paho's re-send
    up.pump(T0 + timedelta(minutes=5))
    assert up.buffer.depth() == 0


def test_safety_net_resends_if_paho_never_does(up) -> None:
    up.resend_after_s = 0
    _connect(up)
    up.enqueue("t", _msg(1, T0))
    up.pump(T0)
    up.on_disconnect(up.client, None, None, OK, None)
    later = T0 + timedelta(minutes=5)
    assert up.pump(later) == 0                           # offline: nothing
    _connect(up)
    assert up.pump(later) == 1
    (_, first), (_, again) = up.client.data()
    assert first["seq"] == again["seq"] == 1
    assert first["buffered"] is False      # went out in the tick it was sampled
    assert again["buffered"] is True       # replayed from the buffer
    assert again["sent_time"] == payload.iso(later)
    assert again["event_time"] == payload.iso(T0)


def test_backlog_replays_oldest_first_within_inflight_limit(up) -> None:
    for seq in range(1, 6):
        up.enqueue("t", _msg(seq, T0 + timedelta(seconds=10 * seq)))
    _connect(up)
    assert up.pump(T0 + timedelta(minutes=1)) == 3
    assert [b["seq"] for _, b in up.client.data()] == [1, 2, 3]
    _ack_all(up)
    assert up.pump(T0 + timedelta(minutes=1)) == 2
    assert [b["seq"] for _, b in up.client.data()] == [1, 2, 3, 4, 5]


def test_backlog_from_an_outage_is_marked_buffered(up) -> None:
    up.enqueue("t", _msg(1, T0))
    up.pump(T0)                            # offline: it stays in the buffer
    _connect(up)
    up.enqueue("t", _msg(2, T0 + timedelta(seconds=10)))
    up.pump(T0 + timedelta(seconds=10))
    assert [(b["seq"], b["buffered"]) for _, b in up.client.data()] == [(1, True), (2, False)]


def test_overdue_puback_holds_new_messages_so_they_go_out_marked_buffered(up) -> None:
    # A silent link: the client still looks connected, but no PUBACK comes back.
    up.stall_after_s = 0.0
    _connect(up)
    up.enqueue("t", _msg(1, T0))
    up.pump(T0)                       # goes out live; its PUBACK never arrives
    up.enqueue("t", _msg(2, T0 + timedelta(seconds=10)))
    assert up.pump(T0 + timedelta(seconds=10)) == 0
    assert up.buffer.depth() == 2     # held back, nothing lost

    _ack_all(up)                      # the link recovers
    up.pump(T0 + timedelta(seconds=20))
    assert [(b["seq"], b["buffered"]) for _, b in up.client.data()] == [(1, False), (2, True)]


def test_puback_before_disconnect_is_not_resent_after_reconnect(up) -> None:
    _connect(up)
    up.enqueue("t", _msg(1, T0))
    up.pump(T0)
    _ack_all(up)                           # acknowledged...
    up.on_disconnect(up.client, None, None, OK, None)   # ...then the link drops
    _connect(up)
    up.pump(T0)
    assert len(up.client.data()) == 1
    assert up.buffer.depth() == 0


def test_puback_arriving_before_publish_returns(up) -> None:
    class RacingClient(FakeClient):
        def publish(self, topic, payload, qos=0, retain=False):
            info = super().publish(topic, payload, qos, retain)
            if not topic.endswith("/status"):
                up.on_publish(self, None, info.mid, OK, None)  # network thread wins the race
            return info

    up.client = RacingClient()
    _connect(up)
    up.enqueue("t", _msg(1, T0))
    up.pump(T0)
    up.pump(T0)
    assert up.buffer.depth() == 0
    assert len(up.client.data()) == 1


def test_no_deadlock_when_client_holds_its_lock_during_callbacks(tmp_path) -> None:
    """paho holds an internal lock while calling on_publish; publish() takes the same lock.

    Regression test: the first end-to-end run deadlocked exactly like this on reconnect.
    """
    paho_lock = threading.Lock()
    wire: queue.SimpleQueue[int] = queue.SimpleQueue()   # mids "sent", awaiting PUBACK

    class LockingClient(FakeClient):
        def publish(self, topic, payload, qos=0, retain=False):
            with paho_lock:
                info = super().publish(topic, payload, qos, retain)
                wire.put(info.mid)
                return info

    ready = threading.Event()
    stop = threading.Event()
    done = threading.Event()
    holder: list[Uplink] = []

    def network_thread() -> None:
        ready.wait()
        u = holder[0]
        while not stop.is_set():
            try:
                mid = wire.get(timeout=0.05)
            except queue.Empty:
                continue
            with paho_lock:                  # PUBACK handled under the client's lock
                time.sleep(0.002)            # widen the window so a lock-order bug always hits
                u.on_publish(u.client, None, mid, OK, None)

    def main_thread() -> None:
        # The SQLite buffer must be created on the thread that uses it, as in the runner
        u = Uplink("TRK-01", StoreAndForwardBuffer(tmp_path / "d.sqlite"), max_inflight=1000)
        u.client = LockingClient()
        _connect(u)
        holder.append(u)
        ready.set()
        for seq in range(1, 300):
            u.enqueue("t", _msg(seq, T0))
            u.pump(T0)
        while u.buffer.depth() and not stop.is_set():   # drain the remaining PUBACKs
            u.pump(T0)
        u.buffer.close()
        done.set()

    threading.Thread(target=network_thread, daemon=True).start()
    threading.Thread(target=main_thread, daemon=True).start()
    finished = done.wait(timeout=10)
    stop.set()
    assert finished, "uplink deadlocked against the client's internal lock"


def test_broker_rejection_is_retried(up) -> None:
    _connect(up)
    up.enqueue("t", _msg(1, T0))
    up.pump(T0)
    (mid, _), = up.client.data()
    up.on_publish(up.client, None, mid, REFUSED, None)
    assert up.pump(T0) == 1
    assert up.buffer.depth() == 1


# ---------------------------------------------------------------- Mode A (evaluation)

@pytest.fixture
def up_a(tmp_path):
    u = Uplink("TRK-01", StoreAndForwardBuffer(tmp_path / "a.sqlite"), max_inflight=3, mode="A")
    u.boot_id = "b1"
    u.client = FakeClient()
    yield u
    u.buffer.close()


def test_mode_a_drops_readings_sampled_while_offline(up_a) -> None:
    up_a.enqueue("t", _msg(1, T0))
    up_a.enqueue("t", _msg(2, T0))
    assert up_a.pump(T0) == 0
    assert up_a.dropped == 2
    assert up_a.buffer.depth() == 0
    _connect(up_a)
    assert up_a.pump(T0) == 0          # nothing comes back after reconnecting
    assert up_a.client.data() == []


def test_mode_a_sends_live_readings_unbuffered(up_a) -> None:
    _connect(up_a)
    up_a.enqueue("t", _msg(1, T0))
    assert up_a.pump(T0) == 1
    (_, body), = up_a.client.data()
    assert body["seq"] == 1 and body["buffered"] is False
    assert up_a.dropped == 0


def test_mode_a_drops_what_doesnt_fit_in_flight(up_a) -> None:
    _connect(up_a)
    for seq in range(1, 6):
        up_a.enqueue("t", _msg(seq, T0))
    assert up_a.pump(T0) == 3          # max_inflight
    assert up_a.dropped == 2
    _ack_all(up_a)
    up_a.pump(T0)
    assert up_a.buffer.depth() == 0


def test_unknown_mode_is_rejected(tmp_path) -> None:
    with pytest.raises(ValueError):
        Uplink("TRK-01", StoreAndForwardBuffer(tmp_path / "x.sqlite"), mode="C")
