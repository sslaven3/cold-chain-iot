# Cold-Chain Shipment Monitor

WVU SENG650 (Cloud Computing & Internet of Things) group project. It extends the SENG564 **WVICBA
Shipment Quality Audit** prototype, replacing NOAA weather as a proxy with **in-truck sensor
telemetry over MQTT**. Trucks lose cellular coverage, so each gateway buffers readings and
uploads them after reconnecting. The cloud deduplicates them, orders them by event time
and rebuilds an accurate incident timeline, and it never reports a false "safe".

- Architecture and plan: [`docs/architecture-and-plan.md`](docs/architecture-and-plan.md)
- VPS setup (Rocky Linux 9 on IONOS): [`docs/vps-setup-runbook.md`](docs/vps-setup-runbook.md)
- SENG564 prototype brief (background): [`docs/reference/seng564-prototype-brief.md`](docs/reference/seng564-prototype-brief.md)

## Repository layout

| Path | What | Owner |
|---|---|---|
| [`sim/`](sim/) | Truck simulator (Python): sensors, thermal model, store-and-forward, faults | Sean |
| [`eval/`](eval/) | Evaluation harness (Python): scenario matrix, scoring, proxy vs. sensor | Sean |
| [`cloud/`](cloud/) | .NET solution: `Cargo.Ingest`, `Cargo.Processor`, `Cargo.Api`, `Cargo.Data`, tests | Leo |
| [`web/`](web/) | React + Vite dashboard (fleet map, shipments, timeline, review) | Sean |
| [`db/`](db/) | SQL-first schema (`migrations/*.sql`), migrate script, dev seed data + [schema tour](db/seed/README.md) | co-owned |
| [`contracts/`](contracts/) | MQTT payload JSON Schemas, topic map, OpenAPI snapshot | co-owned |
| [`infra/`](infra/) | Mosquitto, Caddy, Prometheus, Grafana configs | Sean |
| [`scripts/`](scripts/) | MQTT password generation, network-cut demo tooling | Sean |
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
docker compose up -d --build
docker compose ps
```

| URL (local: `https://localhost`) | What |
|---|---|
| `/` | Dashboard |
| `/swagger` | API docs (OpenAPI) |
| `/api/health` | API + database health |
| `/grafana` | Ops metrics |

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

As of 2026-10-22: the schema, contracts, Compose stack, CI and the service shells are in
place. The stack starts, migrations apply, and `/api/trucks` returns the seeded fleet.
The simulator publishes over MQTT with store-and-forward buffering, status and Last Will;
a 75 s network cut on 12 trucks lost and duplicated nothing (`sim/README.md`). Ingest
(MQTT → Postgres) is due for the first demo on Nov 4; the proposal presentation is Oct 28. Until it lands, `truck-watch`
shows what the cloud would receive.

## Workflow

- Branch from `main`, open a PR, and let CI pass (`.github/workflows/ci.yml`: sim, eval,
  cloud, web, compose config).
- Never commit `.env`, passwords or certificates (see `.gitignore`).
- Never edit an applied migration; add `db/migrations/VNNN__name.sql`.
