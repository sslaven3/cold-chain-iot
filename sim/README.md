# Device side: truck simulator (Python 3.12)

Owner: **Sean**. Everything on the truck side of the MQTT broker.

```
sim/
├── src/truck_sim/
│   ├── __main__.py      # entry point (`truck-sim`): signal handling, then runner.run()
│   ├── runner.py        # the fleet: one Truck + Uplink + MQTT client per truck, tick loop
│   ├── truck.py         # one gateway: sensors + movement -> telemetry/event payloads
│   ├── movement.py      # straight-line driving between WV cities (real road routes: stretch)
│   ├── uplink.py        # buffer-first MQTT sender: QoS 1, status + Last Will
│   ├── buffer.py        # SQLite store-and-forward outbox (one file per truck)
│   ├── thermal.py       # cargo temp lags ambient + solar gain + door
│   ├── ambient/         # AmbientProvider: simulated weather profiles (NOAA GHCN-D provider: stretch)
│   ├── payload.py       # builds payloads matching contracts/*.schema.json
│   ├── faults.py        # fault injector + modem toggle (Nov 4)
│   ├── ground_truth.py  # what really happened, for scoring evaluation runs
│   ├── control_api.py   # sim-control API (FastAPI) on :8090 (Nov 4)
│   └── watch.py         # `truck-watch`: per-truck stream health from the broker's side
├── scenarios/           # scripted demo / evaluation scenarios (JSON)
├── data/noaa/           # prepared GHCN-D CSVs (stretch)
├── data/routes/         # route GeoJSON (stretch)
├── scripts/             # one-off data fetchers for NOAA and routes (stretch)
└── tests/               # pytest; see tests/README.md for the broker test
```

## How a reading gets to the broker

1. Every 10 s of simulated time each truck moves, steps its thermal model and produces a
   telemetry payload, plus event payloads (`boot`, `door_open`, `door_close`). Telemetry
   and events share one `seq` counter per `boot_id`, so the cloud can spot gaps across
   both topics.
2. The uplink **writes every message to the truck's SQLite buffer first**.
3. While connected, it publishes the oldest messages at QoS 1 (up to 100 in flight). A
   message leaves the buffer only when the broker's PUBACK arrives.
4. If the link drops, sampling carries on and the buffer grows. After reconnecting, paho
   re-sends what was in flight with the same message ids, and the uplink replays the
   backlog oldest-first. Messages that waited in the buffer go out with `buffered: true`.
5. On connect each truck publishes a retained `online` status. Its Last Will publishes
   `offline` if it vanishes, which the broker detects about 45 s later (1.5 × the 30 s
   keepalive). A clean shutdown (`docker stop`) publishes `offline` itself.

Two rules in `uplink.py` matter if you change it:

- Never hold the uplink's lock while calling the paho client. paho runs callbacks while
  holding its own locks, so doing so deadlocks (this happened in the first outage test;
  `test_no_deadlock_when_client_holds_its_lock_during_callbacks` guards it).
- Don't forget in-flight messages on disconnect. paho re-sends them itself; re-sending
  them from the buffer as well produced one duplicate per in-flight message.

## Run locally

```bash
cd sim
python -m venv .venv
.venv/Scripts/activate          # Windows; use `source .venv/bin/activate` on Linux/macOS
pip install -e ".[dev]"
pytest                          # unit tests (no broker needed)
ruff check .
```

Against the real broker (from the repo root, with `.env` and the MQTT password file in
place):

```bash
docker compose up -d mosquitto truck-sim
set -a; . ./.env; set +a
truck-watch --validate          # per-truck msgs, gaps, dups, buffered, lateness, status
sh scripts/outage.sh cut        # wait > 45 s: status turns offline (Last Will)
sh scripts/outage.sh restore    # backlog replays: buffered rises, gaps/dups stay 0
```

`truck-watch` reports a few gaps per truck if it starts after the simulator: it simply
missed the first seqs. Start it first for exact counts, or pass `--from-first-seen` to
count gaps from the first seq it saw.

For check-ins, `bash scripts/demo.sh` (on the VPS, needs tmux) runs all of this in one
split-screen tmux session: truck-watch, the ingest log and the database update live
while a narrator pane walks through a network cut and restore.

Settings come from environment variables; see the "Truck simulator" block in
`../.env.example`.
