# Cold-Chain Shipment Monitor

WVU SENG650 (Cloud Computing & Internet of Things) group project. It extends the SENG564 **WVICBA
Shipment Quality Audit** prototype, replacing NOAA weather as a proxy with **in-truck sensor
telemetry over MQTT**. Trucks lose cellular coverage, so each gateway buffers readings and
uploads them after reconnecting. The cloud stores each reading exactly once, checks
cargo temperatures by the time each reading was taken (so problems during an outage
still show up), and never reports a missing stretch of data as "safe".

- Architecture and plan: [`docs/architecture-and-plan.md`](docs/architecture-and-plan.md)
  (committed scope in §1–§9; stretch goals in §11)
- VPS setup (Rocky Linux 9 on IONOS): [`docs/vps-setup-runbook.md`](docs/vps-setup-runbook.md)
- SENG564 prototype brief (background): [`docs/reference/seng564-prototype-brief.md`](docs/reference/seng564-prototype-brief.md)

## Repository layout

| Path | What | Owner |
|---|---|---|
| [`sim/`](sim/) | Truck simulator (Python): sensors, thermal model, store-and-forward, faults | Sean |
| [`eval/`](eval/) | Evaluation harness (Python): outage scenarios, Mode A vs. B, scoring | Sean |
| [`cloud/`](cloud/) | .NET solution: ingestion, excursion detection, read-only API, tests | Leo |
| [`web/`](web/) | React + Vite dashboard (truck status, shipments, temperature chart in °F) | Sean |
| [`db/`](db/) | SQL-first schema (`migrations/*.sql`), migrate script, dev seed data + [schema tour](db/seed/README.md) | co-owned |
| [`contracts/`](contracts/) | MQTT payload JSON Schemas, topic map, OpenAPI snapshot | co-owned |
| [`infra/`](infra/) | Mosquitto and Caddy configs (Prometheus and Grafana are stretch) | Sean |
| [`scripts/`](scripts/) | MQTT password and certificate generation, network-cut demo tooling | Sean |
| [`hardware/`](hardware/) | Optional ESP32 "truck" (stretch goal) | anyone |
| [`docs/`](docs/) | Plan, runbook, report material | everyone |

The language boundary is the MQTT broker: device side Python, cloud side C#. Three
contracts hold it together (see [`contracts/README.md`](contracts/README.md)). Changes to
any of them need a PR reviewed by both sides.

## Quick start (local or VPS)

Prerequisites: Docker with Compose v2. For component work you also need Python 3.12+,
the .NET 10 SDK and Node 22.

```bash
cp .env.example .env                 # then replace every REPLACE_ME (instructions inside)
sh scripts/make-mqtt-passwd.sh       # generates infra/mosquitto/passwd (gitignored)
sh scripts/make-mqtt-certs.sh        # MQTT CA and per-truck client certificates (gitignored)
docker compose up -d --build
docker compose ps
```

| URL (local: `https://localhost`) | What |
|---|---|
| `/` | Dashboard |
| `/swagger` | API docs (OpenAPI) |
| `/api/health` | API + database health |
| `/grafana` | Ops metrics (stretch) |

Locally Caddy uses its own self-signed certificate; accept the browser warning. On the VPS,
set `DOMAIN` in `.env` to the server's DNS name and Caddy gets a Let's Encrypt certificate.

Only Caddy publishes public ports (80/443). Postgres (`127.0.0.1:5432`) and the
sim-control API (`127.0.0.1:8090`) bind to localhost; reach them over an SSH tunnel.

Useful commands:

```bash
docker compose logs -f cargo-ingest      # follow one service
docker compose up -d --build cargo-api   # rebuild one service after a change
sh scripts/outage.sh cut                 # cut every truck off the broker (demo)
sh scripts/outage.sh restore
docker compose down                      # stop (keeps data)
docker compose down -v                   # stop and delete all data
```

Per-component dev loops are in each folder's README.

## Status

As of 2026-11-17 (Sprint 3, Nov 11 – 25): the whole pipeline runs on the VPS. Twelve
simulated trucks publish over MQTT with store-and-forward buffering; ingest validates
each message and stores it once; `Cargo.Processor` detects heat and freeze excursions,
including from readings that arrive late from a truck's buffer; and the read-only API
serves trucks, readings and shipments with their excursions. The dashboard runs on that
API: truck status, the shipment list with excursion counts, and each shipment's
temperature chart in °F with excursions and No Data periods marked.

For the evaluation, the simulator can also run without its buffer (`UPLINK_MODE=A`), and
`coldchain-eval` runs the Mode A vs. Mode B outage matrix on the VPS and scores it against
the simulator's ground truth (`eval/README.md`). Sprint 4 runs the full matrix, adds
charts and the security check, and ends with the final documentation and a recorded demo
on Dec 9.

Scope was reduced on 2026-10-28 to match the proposal. Some code in the repo is
scaffolding for stretch goals (Processor alerts, the SignalR hub, the fleet map, NOAA and
route fetchers, Mode B2, proxy vs. sensor, Grafana). It stays, but the committed plan
doesn't depend on it; see the architecture doc §11.

## Workflow

- Branch from `main`, open a PR, and let CI pass (`.github/workflows/ci.yml`: sim, eval,
  cloud, web, compose config).
- Never commit `.env`, passwords or certificates (see `.gitignore`).
- Never edit an applied migration; add `db/migrations/VNNN__name.sql`.
