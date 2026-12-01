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
- Azure cloud edition: [`docs/azure-deployment-plan.md`](docs/azure-deployment-plan.md) and
  [`scripts/azure/`](scripts/azure/README.md)
- REST API: [`contracts/api-draft.md`](contracts/api-draft.md) and the OpenAPI snapshot
  [`contracts/openapi/openapi.json`](contracts/openapi/openapi.json)
- SENG564 prototype brief (background): [`docs/reference/seng564-prototype-brief.md`](docs/reference/seng564-prototype-brief.md)

## Repository layout

| Path | What | Owner |
|---|---|---|
| [`sim/`](sim/) | Truck simulator (Python): sensors, thermal model, store-and-forward, faults | Sean |
| [`eval/`](eval/) | Evaluation harness (Python): outage scenarios, Mode A vs. B, scoring | Sean |
| [`cloud/`](cloud/) | .NET solution: ingestion, excursion detection, verdicts, alerts, REST API and live updates, tests | Leo (Sean: stretch features) |
| [`web/`](web/) | React + Vite dashboard (fleet map, shipments, temperature timeline in °F, alerts, reviews) | Sean |
| [`db/`](db/) | SQL-first schema (`migrations/*.sql`), migrate script, dev seed data + [schema tour](db/seed/README.md) | co-owned |
| [`contracts/`](contracts/) | MQTT payload JSON Schemas, topic map, OpenAPI snapshot | co-owned |
| [`infra/`](infra/) | Mosquitto and Caddy configs (Prometheus and Grafana are stretch) | Sean |
| [`scripts/`](scripts/) | MQTT password and certificate generation, the demo (`demo.sh`), the Azure edition (`azure/`) | Sean |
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
| `/hubs/live` | Live updates (SignalR) |
| `/grafana` | Ops metrics (stretch) |

Locally Caddy uses its own self-signed certificate; accept the browser warning. On the VPS,
set `DOMAIN` in `.env` to the server's DNS name and Caddy gets a Let's Encrypt certificate.

Reads (`GET`) are open. Every `POST` (new shipment, depart, arrive, review, acknowledge an
alert) needs the write key from `API_WRITE_KEY` in `.env`, sent as `X-Api-Key`; the
dashboard asks for it once per browser. With `API_WRITE_KEY` empty, writes are off.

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

As of 2026-11-30 (Sprint 4, Nov 25 – Dec 9): the committed plan (§1–§9) is done, and so
are most of the stretch goals. Twelve simulated trucks publish over MQTT with
store-and-forward buffering, logging in with client certificates; ingest validates each
message and stores it once, along with door and boot events and online/offline sessions;
and `Cargo.Processor` finds heat and freeze excursions, including from readings that
arrive late from a truck's buffer. On top of that, added Nov 22 – 30:

- **Verdicts and reviews:** each shipment gets a SENG564 verdict (Not Flagged, Flagged,
  Incomplete / Unable to Verify, or Flagged + Incomplete), and a reviewer can record an
  outcome on an arrived one. Every review and alert acknowledgment goes to `audit_log`.
- **Alerts:** one per excursion (critical, marked retroactive when found from buffered
  readings), verdict changes, sequence gaps (open, then backfilled or lost), and trucks
  going offline.
- **Shipments through the API:** create, depart, and arrive, behind a write key; the
  dashboard's New shipment page and the eval harness use them.
- **Dashboard:** a fleet map, each shipment's timeline (built on the server), alerts,
  reviews, and live updates over SignalR.
- **Evaluation:** the Mode A vs. Mode B matrix (24 runs, Nov 17) and a short-freeze case
  (Nov 30) in which Mode A misses the excursion entirely; see `eval/README.md`.
- **Azure cloud edition:** the same stack on Event Grid MQTT, PostgreSQL Flexible Server,
  and Container Apps, created and removed by `scripts/azure/`. The VPS stays the primary
  stack.

Still stretch (architecture doc §11): real NOAA weather and road routes, the ESP32 truck,
reports, Mode B2, the proxy-vs-sensor comparison, and Grafana dashboards (Prometheus and
Grafana run, but nothing is set up in them). Final documentation and a recorded demo and
presentation video are due Dec 9.

## Workflow

- Branch from `main`, open a PR, and let CI pass (`.github/workflows/ci.yml`: sim, eval,
  cloud, web, compose config).
- Never commit `.env`, passwords or certificates (see `.gitignore`).
- Never edit an applied migration; add `db/migrations/VNNN__name.sql`.
