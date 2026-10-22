import random
from datetime import UTC, datetime, timedelta

from truck_sim.ambient import SyntheticAmbient
from truck_sim.movement import CITIES, Mover, MoveState, distance_km
from truck_sim.truck import Truck


def test_drives_to_destination_then_unloads_with_door_events() -> None:
    m = Mover(random.Random(3), "Morgantown", timer_s=0)
    events: list[str] = []
    events += m.advance(10)                     # dwell over: departs
    assert m.state is MoveState.DRIVING
    dest = m.destination
    trip_km = distance_km(CITIES["Morgantown"], CITIES[dest])
    for _ in range(int(trip_km / 60 * 360) + 10):  # 10 s steps; 60 km/h leaves margin below cruise
        events += m.advance(10)
        if m.state is not MoveState.DRIVING:
            break
    assert m.state is MoveState.UNLOADING and m.door_open
    assert (m.lat, m.lon) == CITIES[dest] and m.speed_kph == 0
    for _ in range(15 * 6 + 1):                 # unloading lasts at most 15 min
        events += m.advance(10)
    assert events == ["door_open", "door_close"]
    assert not m.door_open and m.parked


def test_truck_seq_is_shared_by_events_and_telemetry() -> None:
    truck = Truck("TRK-01", SyntheticAmbient(seed=1), random.Random(1), start_city="Wheeling")
    t = datetime(2026, 7, 12, 18, 0, tzinfo=UTC)
    seqs = [truck.boot(t)[1]["seq"]]
    kinds = set()
    for i in range(1, 4000):
        for kind, msg in truck.step(t + timedelta(seconds=10 * i), timedelta(seconds=10)):
            kinds.add(kind)
            seqs.append(msg["seq"])
    assert seqs == list(range(1, len(seqs) + 1))   # contiguous across both topics
    assert kinds == {"telemetry", "events"}         # it drove somewhere and unloaded
