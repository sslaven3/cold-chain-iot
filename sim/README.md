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
│   ├── faults.py        # fault types and modem state; Truck.sample() applies them
│   ├── ground_truth.py  # what really happened, for scoring evaluation runs
│   ├── control.py       # applies outages, faults, and scenario steps in the main loop
│   ├── scenario.py      # loads and validates scenarios/*.json
│   ├── control_api.py   # sim-control API (FastAPI) on :8090
│   └── watch.py         # `truck-watch`: per-truck stream health from the broker's side
├── scenarios/           # scripted demo and evaluation scenarios (JSON)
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

A dropped link can take up to a keepalive (30 s) to show up as a disconnect. A PUBACK
normally takes milliseconds, so one that is 5 s overdue counts as a stalled link: the
uplink stops handing messages to paho, and they wait in the buffer. So at most about one
reading per truck is sent before the stall is noticed. That reading arrives late with
`buffered: false`, because paho re-sends it unchanged. To measure lateness exactly, use
`received_at - event_time`, not the flag.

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

Against the real broker (from the repo root, with `.env`, the MQTT password file, and the
certificates from `scripts/make-mqtt-certs.sh` in place):

```bash
docker compose up -d mosquitto truck-sim
set -a; . ./.env; set +a
truck-watch --validate          # per-truck msgs, gaps, dups, buffered, lateness, status
sh scripts/outage.sh cut        # wait > 45 s: status turns offline (Last Will)
sh scripts/outage.sh restore    # backlog replays: buffered rises, gaps/dups stay 0
```

### Logging in: certificate or password

In compose, each truck logs in on the broker's TLS port 8883 with its own client
certificate (`MQTT_TLS_DIR=/run/mqtt-certs`, holding `ca.crt` and `TRK-NN.crt`/`.key`). The
broker takes the username from the certificate's CN, so the ACL still works by truck id.
Leave `MQTT_TLS_DIR` empty to fall back to `MQTT_TRUCK_PASSWORD` on port 1883. The same
settings work against Azure Event Grid MQTT (`scripts/azure/`): there the folder has no
`ca.crt`, so the simulator checks the broker's public certificate against the system's
trusted roots, and it accepts lower-case file names (`trk-01.crt`), because Container
Apps mounts secrets that way.

`truck-watch` uses the ingest password on 1883 by default; `--tls-dir
infra/mosquitto/certs/ingest --port 8883` logs in with the ingest certificate instead.

`truck-watch` reports a few gaps per truck if it starts after the simulator: it simply
missed the first seqs. Start it first for exact counts, or pass `--from-first-seen` to
count gaps from the first seq it saw.

For check-ins, `bash scripts/demo.sh` (on the VPS, needs tmux) runs all of this in one
split-screen tmux session: truck-watch, the ingest log and the database update live
while a narrator pane walks through a network cut and restore. It ends with the headline:
a heat soak on TRK-07 during an outage, caught retroactively after reconnect
(`coldchain-eval demo`, see `../eval/README.md`). `DEMO_HEAT=0` skips that part. On one
screen, give the terminal half and the dashboard the other: under 180 columns the script
switches to a compact layout with just the narrator and database panes
(`DEMO_LAYOUT=full` or `compact` overrides it).

## Weather, outages, and scenarios

`AMBIENT_PROFILE` sets the weather: `mild_day` (default), `summer_heat`, or `winter_freeze`.
`mild_day` keeps cargo inside its limits. The other two can push any truck past a limit.

The sim-control API is on `127.0.0.1:8090` on the VPS:

```bash
curl -s localhost:8090/trucks                              # modem, faults, backlog per truck
curl -s -X POST localhost:8090/trucks/TRK-04/modem/offline # one truck loses coverage
curl -s -X POST localhost:8090/trucks/TRK-04/modem/online
curl -s -X POST "localhost:8090/trucks/TRK-07/faults/heat_soak?duration_s=3600"
curl -s localhost:8090/scenarios
curl -s -X POST localhost:8090/scenarios/one_truck_outage/run
```

Faults are `heat_soak`, `freeze`, `door_open`, `shock`, and `probe_failure`. Durations are
simulated seconds. A per-truck outage publishes `offline` straight away, unlike a network
cut, where the Last Will takes about 45 s.

A scenario runs in one of two ways:

- **In the running fleet (demos):** the `POST /scenarios/<name>/run` above. Steps start
  from now at the current `SIM_SPEED`. The file's start time, seed, weather, and duration
  don't apply.
- **On its own (evaluation):** a fresh fleet at the scenario's start time, seed, and
  weather, which exits when it finishes. Readings carry the scenario's dates, and the
  run's ground truth lands in `logs/<scenario>-<time>/ground_truth.jsonl`. It uses the
  same truck ids as the live fleet, so stop that first:

  ```bash
  docker compose stop truck-sim
  docker compose run --rm -e SIM_SCENARIO=heat_soak_during_outage -e SIM_SPEED=60 truck-sim
  docker compose start truck-sim
  ```

  The evaluation harness (`../eval/README.md`) runs these for its whole matrix.

**Uplink mode.** `UPLINK_MODE=B` (the default) is store-and-forward. `UPLINK_MODE=A` is the
evaluation's baseline: a reading that can't be published straight away is dropped instead
of buffered, and the stats line counts it as `dropped`. QoS 1 stays on in both modes, so
the buffer is the only difference.

Settings come from environment variables; see the "Truck simulator" block in
`../.env.example`.
