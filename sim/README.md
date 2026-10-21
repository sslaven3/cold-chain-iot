# Device side: truck simulator (Python 3.12)

Owner: **Sean**. Everything on the truck side of the MQTT broker.

```
sim/
├── src/truck_sim/
│   ├── __main__.py      # entry point: runs NUM_TRUCKS trucks in one process
│   ├── config.py        # env-driven settings, topic names
│   ├── truck.py         # one gateway: sensors -> payload -> buffer -> modem -> broker
│   ├── thermal.py       # cargo temp lags ambient + solar gain + door
│   ├── ambient/         # AmbientProvider interface; synthetic now, NOAA GHCN-D later
│   ├── payload.py       # builds payloads matching contracts/*.schema.json
│   ├── buffer.py        # SQLite store-and-forward outbox
│   ├── faults.py        # fault injector + modem toggle
│   ├── ground_truth.py  # what really happened, for scoring evaluation runs
│   └── control_api.py   # sim-control API (FastAPI) on :8090
├── scenarios/           # scripted demo / evaluation scenarios (JSON)
├── data/noaa/           # prepared GHCN-D CSVs (committed)
├── data/routes/         # route GeoJSON (committed)
├── scripts/             # one-off data fetchers
└── tests/               # pytest; contract tests validate against ../contracts
```

## Run locally

```bash
cd sim
python -m venv .venv
.venv/Scripts/activate          # Windows; use `source .venv/bin/activate` on Linux/macOS
pip install -e ".[dev]"
pytest
ruff check .
truck-sim                       # dry run until MQTT publishing lands
```

Settings come from environment variables; see the "Truck simulator" block in
`../.env.example`.
