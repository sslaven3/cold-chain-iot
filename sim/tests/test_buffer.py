from truck_sim.buffer import StoreAndForwardBuffer


def test_fifo_and_ack(tmp_path) -> None:
    buf = StoreAndForwardBuffer(tmp_path / "TRK-01.sqlite")
    for seq in range(1, 4):
        buf.put("t", {"boot_id": "b1", "seq": seq})
    buf.put("t", {"boot_id": "b1", "seq": 2})  # duplicate put is ignored
    assert buf.depth() == 3
    assert [s for _, s, _, _ in buf.oldest(2)] == [1, 2]
    buf.ack("b1", 1)
    assert [s for _, s, _, _ in buf.oldest(10)] == [2, 3]
    buf.close()


def test_survives_restart(tmp_path) -> None:
    path = tmp_path / "TRK-01.sqlite"
    buf = StoreAndForwardBuffer(path)
    buf.put("t", {"boot_id": "b1", "seq": 1})
    buf.close()
    assert StoreAndForwardBuffer(path).depth() == 1
