# Cold-Chain Shipment Monitor: Architecture & Plan (v4)

SENG650 Group Project. Idea 1, extending the SENG564 WVICBA Shipment Quality Audit Platform.
Status: v4. Scope reduced on 2026-10-28 to match the proposal and presentation; everything cut moved to **Stretch goals** (§11). Last updated 2026-11-30.

> **As of 2026-11-30:** the committed plan (§1–§9) is done, and so are most stretch goals: verdicts, reviews, alerts, sequence-gap tracking, shipment write endpoints, the server-side timeline, live updates, the fleet map, and an Azure cloud edition. §1–§9 still describe the committed scope as planned, with notes where the built system goes further; §11 marks what's done, and §12 records each decision.

## 1. Concept

SENG564 flagged craft-beer shipments using NOAA weather at the pickup and destination points. That data was a proxy for the environment, not a measurement of the beer. SENG650 replaces the proxy with **in-truck sensor telemetry** sent over MQTT. The system also has to cope with what real trucks do: lose cellular coverage. Each truck gateway buffers readings while offline and uploads them after reconnecting. The cloud stores each reading exactly once and checks it against the temperature limits using the time it was taken, so a problem that happened during an outage still shows up after the truck reconnects.

Rules carried over from SENG564:
- **Never report a false "safe."** A period with no readings is shown as **No Data**, which is a separate state from **Safe**.
- Thresholds stay configurable: heat above 85°F (29.4°C), freeze below 32°F (0°C).

Context note: most WVICBA carriers do **not** run refrigerated trucks. The failure scenarios are therefore heat soak (a truck parked in the sun), winter freeze and a door left open, rather than only a reefer failure.

### Goals (same as the proposal)

| ID | Goal |
|---|---|
| G1 | **End-to-end pipeline:** about 12 simulated trucks → MQTT → C# ingestion → PostgreSQL → minimal REST API → React dashboard, in Docker Compose on one VPS. |
| G2 | **Nothing lost or doubled during outages:** store-and-forward buffer and `seq`/`boot_id` on the truck; validation and idempotent inserts in the cloud. |
| G3 | **Excursion detection, including late data:** cargo temperatures checked against the scenario's heat and freeze thresholds by `event_time`, so backfilled readings are checked when they arrive. The dashboard shows gaps as No Data. |
| G4 | **Measured results:** the same outage scenarios with and without the buffer (Mode A vs. Mode B), scored against the simulator's ground truth. |

Out of scope for the committed plan: maps and GPS display, real NOAA data, alerts, verdicts and reviews, reports, live push to the browser, ops metrics. See §11; maps, alerts, verdicts, reviews, and live push were added later as stretch goals.

## 2. Architecture (single VPS, 8 vCPU / 16 GB, Docker Compose)

```
┌──────────────────────────── field_net ────────────────────────────┐
│ truck-sim ×12 (Python)                                            │
│  • sensors used by the core: cargo temp ×2, ambient, door         │
│  • simulated weather profiles: summer heat, winter freeze, mild   │
│  • thermal model: cargo temp lags ambient + solar gain + door     │
│  • store-and-forward buffer (SQLite), monotonic seq + boot_id     │
│  • outage switch + scripted scenarios, ground-truth log           │
└───────────────────────────────┬───────────────────────────────────┘
                                │ MQTT over TLS, QoS 1, Last Will
┌───────────────────────────────▼──────────── cloud_net ────────────┐
│ Mosquitto 2 (per-truck credentials + ACLs, retained status)       │
│        │  wvicba/v1/trucks/+/#                                    │
│        ▼                                                          │
│ Cargo.Ingest (C#, MQTTnet): deserialize → validate →              │
│        INSERT ... ON CONFLICT DO NOTHING                          │
│        ▼                                                          │
│ PostgreSQL 16 + TimescaleDB (readings hypertable, shipments, ...) │
│        ▲                                                          │
│ Excursion detection (C#): cargo temp vs. heat/freeze thresholds   │
│        ▼                                                          │
│ Cargo.Api (ASP.NET Core): read-only endpoints, Swagger            │
│        ▼                                                          │
│ Caddy (HTTPS reverse proxy) → React dashboard (no map)            │
└───────────────────────────────────────────────────────────────────┘
```

**As built (2026-11-30)**, beyond the diagram: Mosquitto also has a TLS listener on 8883 where trucks and ingest log in with X.509 client certificates; `Cargo.Processor` also sets verdicts, tracks sequence gaps, and raises alerts; `Cargo.Api` also has write endpoints behind an API key and a SignalR hub (`/hubs/live`) fed by Postgres NOTIFY triggers; and the dashboard has a fleet map. The same services also run on Azure (Event Grid MQTT, PostgreSQL Flexible Server, and Container Apps; `docs/azure-deployment-plan.md`).

Why a single VPS:
- Faster to set up.
- One system clock makes detection-delay measurements exact, with no clock skew between hosts.
- Network cuts are reproducible with the simulator's outage switch.

Ingest writes straight to Postgres, not through REST. The REST API is the read interface for people and the UI.

**Mixed languages (Python + C#).** Each service runs in its own container, so the language is a per-service choice. Three contracts hold the system together, and they live in the repo:
1. **SQL-first schema** in `db/migrations/*.sql`, applied by a one-shot `migrate` container. No EF Core migrations, because TimescaleDB hypertables need raw SQL anyway. Neither language owns the schema.
2. **MQTT payload JSON Schema** (`contracts/telemetry.schema.json`), used by the simulator and ingest.
3. **OpenAPI spec**, generated by the C# API through Swashbuckle. The React client validates against it.

The language boundary sits at the MQTT broker, which is also where the device/cloud boundary sits. Leo is writing the cloud side by hand as a learning goal, so its scope is limited to the items in §8.

.NET solution layout (`cloud/Cargo.sln`):
- `Cargo.Data`: shared models + Dapper repositories (Npgsql)
- `Cargo.Ingest`: Worker Service, MQTTnet subscriber → validated, idempotent writes
- `Cargo.Processor`: basic excursion detection (where it finally lives, here or in ingest, is Leo's call)
- `Cargo.Api`: ASP.NET Core read-only REST API
- `Cargo.Tests`: xUnit; focused unit tests plus a few integration tests

Ingest (core):
- **Subscribe** to `wvicba/v1/trucks/+/#` at QoS 1.
- **Deserialize** with `TelemetryJson.Options` (snake_case).
- **Validate** required fields and ranges (or against the telemetry JSON Schema). Reject malformed or invalid messages and log them.
- **Insert idempotently**: `INSERT ... ON CONFLICT DO NOTHING` on the readings unique key, so a reading delivered twice is stored once.

Ingest hardening (persistent session, shared subscription, ack after commit, batching, duplicate counting, `NOTIFY`) is a stretch goal (§11). Leo's ingest has had the persistent session and ack after commit since October, and reconnecting after a broker or database outage was added in Sprint 3; batching and duplicate counting were not added.

## 3. Telemetry

**Topics**
- `wvicba/v1/trucks/{truck_id}/telemetry`: periodic sample (default every 10 s of simulated time)
- `wvicba/v1/trucks/{truck_id}/events`: door open/close, boot
- `wvicba/v1/trucks/{truck_id}/status`: retained message, `online` or `offline`; the LWT publishes `offline`

**Telemetry payload (JSON)**
```json
{
  "v": 1, "truck_id": "TRK-07", "boot_id": "b3f1", "seq": 18234,
  "event_time": "2026-11-12T15:04:10Z", "sent_time": "2026-11-12T15:41:02Z",
  "buffered": true, "shipment_id": "SHIP-0042",
  "cargo_temp_c": [24.8, 26.1], "ambient_temp_c": 31.2, "humidity_pct": 48.0,
  "light_lux": 3.0, "shock_g": 0.4, "door_open": false,
  "gps": {"lat": 39.6295, "lon": -79.9559, "speed_kph": 0.0, "heading": 0},
  "battery_pct": 81, "rssi_dbm": -97, "buffer_depth": 221
}
```
The payload contract is unchanged. The core features use `cargo_temp_c`, `ambient_temp_c`, `door_open`, `buffered` and the identity fields. GPS, light, shock, battery and RSSI are still sent but are only used by stretch features. All temperatures on the wire, in the database and in the API are **°C**; the dashboard converts to °F for display (§7).

## 4. Data model (PostgreSQL + TimescaleDB)

Used by the core:
- `carriers`, `trucks`, `devices`
- `product_profiles`: heat and freeze thresholds per product (cans, bottles, kegs)
- `shipments`: batch, beer, brewer, container, profile, truck, origin/destination, departed/arrived
- `readings` (hypertable): the payload fields plus `received_at`; unique on `(truck_id, boot_id, seq, event_time)`
- `device_events`: door, boot
- `excursions`: type, start/end, peak, `detected_at`

Already in the schema for stretch features: `connectivity_sessions`, `coverage_gaps`, `alerts`, `reviews`, `audit_log`, `ingest_stats`, `rejected_messages`, and the verdict/review columns on `shipments`. All but `ingest_stats` and `rejected_messages` are written now (V006–V011 added what they needed).

Readings are linked to a shipment **by truck and time window** (view `shipment_readings`, migration V003). Shipments for scenarios and demos are loaded with SQL (seed or scenario scripts); creating them through the API is stretch. (Done 2026-11-30: the eval harness and the dashboard create shipments through the API; the dev seed is still SQL.)

**Timeline states per interval (dashboard):** Safe · Excursion · No Data · Backfilled (arrived late).

## 5. Key correctness mechanisms

- **Store-and-forward:** the truck writes every reading to its SQLite buffer first and removes it only after the broker acknowledges it (PUBACK).
- **Idempotency:** QoS 1 is at-least-once, so duplicates are expected. The unique key plus `ON CONFLICT DO NOTHING` stores each reading once.
- **Ordering:** detection runs on device `event_time`, never arrival order. `received_at - event_time` measures lateness.
- **Late data is still checked:** `Cargo.Processor` re-checks every 15 seconds each shipment that received readings since the last check (selected by `received_at`), over all its readings by `event_time`. A reading that arrives from the buffer after an outage is checked the same way as a live one, and an excursion found only from buffered readings is labeled `retroactive`.
- **Excursion rule:** cargo temperature above the heat threshold or below the freeze threshold, on any probe. A run of out-of-range readings is one excursion. A gap in the readings does not end it, because missing data is not evidence of recovery: only a reading with every probe back in range does, and the excursion ends at the last out-of-range reading. Re-checks update the stored excursion (matched by type and overlapping time) rather than adding a new one. Rules only, no ML. Minimum-duration limits and degree-minutes are stretch.
- **Data completeness:** the share of 10-second slots in a window that hold at least one reading. Each excursion stores the completeness of its own window, so a stretch with missing data never reads as 100%.
- **No false "safe":** the dashboard shows any interval without readings as No Data. Sequence-gap tracking in the database (`coverage_gaps`) is stretch (done 2026-11-30, V008). A shipment with missing data gets the verdict Incomplete / Unable to Verify, never Not Flagged.

## 6. Evaluation

Seeded scenarios run identically under each mode and are scored against the simulator's ground-truth log.
- **Mode A:** upload only while connected (no buffer).
- **Mode B:** buffered store-and-forward (QoS 1, oldest first).
- **Variables:** outage length (e.g., 1, 5, 15, 60 min sim time), when the excursion starts relative to the outage, number of trucks.
- **Metrics:** readings lost, duplicate readings stored, excursions detected vs. ground truth, detection delay (excursion start → `detected_at`).
- **Targets for Mode B:** 0 lost, 0 duplicates stored, every excursion detected.
- **Results:** Mode B met every target in all 12 of its runs in the Nov 17 matrix; Mode A lost from 0.83% to 37.5% of TRK-07's readings, depending on the outage. In that matrix every excursion outlasted its outage, so both modes had a recall of 1. A short-freeze case added on Nov 30, an excursion that starts and ends inside the outage, gives Mode A a recall of 0 and Mode B 3/3. Tables: `eval/results/summary/`.

## 7. Dashboard (core)

React + Vite, reading from `Cargo.Api` (polling; no live push). *As built:* live updates over SignalR, with polling kept as a fallback; a fleet map; Alerts and New shipment pages; and a Review card on each arrived shipment.
- **Trucks:** online/offline status and last reading time for each truck. No map.
- **Shipments:** list with status and excursion count.
- **Shipment detail:** cargo temperature chart over time with the heat and freeze thresholds, excursions marked, and gaps shown as No Data; list of excursions.
- **Units:** the API returns °C. The dashboard converts every temperature (readings, thresholds, excursion peaks) to °F before display, with one shared conversion helper (°F = °C × 9/5 + 32).

## 8. Schedule and owners

Four two-week sprints, aligned to the Wednesday 6 PM check-ins. Each check-in is a progress presentation, a demo, or both; the format for each week depends on what is ready. The last check-in of each sprint is also the sprint review.

| Sprint | Dates | Sean | Leo | Check-ins |
|---|---|---|---|---|
| **1. Foundation** | Oct 14 – Oct 28 | VPS, Compose, CI; schema + seed; simulator with store-and-forward; dashboard pages on mock data | Receive and deserialize telemetry | Oct 28: proposal presentation |
| **2. Data into the database** | Oct 28 – Nov 11 | Outage switch, 12 trucks, scripted scenarios; simulated weather profiles | Validation; persistence; duplicate prevention; basic REST API (health, trucks, readings); unit tests for deserialization and validation | Nov 4, Nov 11. Target: a network cut loses nothing and stores no duplicates; the API returns stored data |
| **3. Detection and display** | Nov 11 – Nov 25 | Dashboard on real data (truck status, shipment list, temperature chart, °C → °F display); evaluation scenarios and scoring | Excursion detection; shipment and excursion endpoints; integration tests (ingest + persistence) and excursion unit tests | Nov 18, Nov 25 (feature freeze and the last live demo; Thanksgiving week, may be online) |
| **4. Evaluation and delivery** | Nov 25 – Dec 9 | Run Mode A vs. B; charts; security check (MQTT TLS, ACLs, HTTPS) | Bug fixes and test gaps | No live check-ins. Dec 9: final documentation and a recorded demo and presentation video |

## 9. Team and roles

The split is by language, which is also the device/cloud boundary. The SQL schema, payload schema and OpenAPI contract are co-owned.

- **Sean:** infrastructure (VPS, Docker Compose, Caddy, CI), MQTT broker configuration, truck simulator, database design, React dashboard, evaluation.
- **Leo:** MQTT ingestion, validation, PostgreSQL persistence, duplicate prevention, minimal REST API, basic excursion detection, focused unit and integration tests.
- **Both:** analysis and design, contracts, code review, check-ins, final presentation and report.

Everyone writes tests for their own component and a section of the report.

## 10. Stack

- **Device side and evaluation (Python 3.12):** paho-mqtt, SQLite buffer, pandas for results, psycopg 3 (for scoring evaluation runs against the DB; the harness writes only its own `EVAL-` shipments).
- **Cloud side (C# / .NET 10 LTS):** MQTTnet 5, Worker Services, ASP.NET Core, Npgsql + Dapper, Swashbuckle (OpenAPI), xUnit.
- **Infrastructure:** Mosquitto 2, PostgreSQL 16 + TimescaleDB, Caddy, Docker Compose, GitHub + Actions.
- **UI:** React + Vite + Recharts.

## 11. Stretch goals

None of these are committed. Several already have scaffolding in the repo; it stays, but nothing in the core depends on it.

**Done (2026-11-30):** the shipment endpoints (`POST /api/shipments`, `/depart`, `/arrive`; see `contracts/api-draft.md`). Shipments can now be created through the API, and the eval harness and the dashboard's New shipment page do; the dev seed still loads its ten with SQL. Everything marked done below is on the VPS.

**Device side and data**
- **Real NOAA weather:** GHCN-D daily TMAX/TMIN from `s3://noaa-ghcn-pds` for 3–4 WV routes on real historical days, interpolated to hourly with a diurnal curve (`sim/scripts/fetch_noaa.py`, `sim/src/truck_sim/ambient/noaa.py`, `sim/data/noaa/`). Optional upgrade: NOAA ISD hourly observations.
- **Real road routes:** OSRM road geometry stored as GeoJSON so GPS follows real roads (`sim/scripts/fetch_routes.py`, `sim/data/routes/`).
- **Light and shock rules:** light-strike limits for bottles, shock limits for rough handling.
- **Real hardware "truck":** an ESP32 (or Shelly H&T) publishing the same payload to the same broker; parts list and experiments (thermal-model calibration, real Wi-Fi store-and-forward) are in `hardware/README.md`.

**Cloud side**
- **Ingest hardening:** persistent session (clean session off) and shared subscription `$share/ingest/...` for 1–2 workers; manual acknowledgement after the database commit; batching through a `Channel<T>` with multi-row `INSERT ... unnest` or COPY; duplicate and lateness counts in `ingest_stats`; invalid messages stored in `rejected_messages`; `NOTIFY readings_ingested` after commit. **Done:** the persistent session and acknowledgement after commit (in Leo's ingest since October), and reconnecting after a broker or database outage (PRs #17 and #20). The `$share` subscription is the code's default and is used on Azure; the VPS uses a plain one because Mosquitto 2.0 drops `$share` subscriptions on restart. V009's triggers send the NOTIFY instead. **Not done:** batching, `ingest_stats`, and `rejected_messages` (invalid messages are logged).
- **Processor features:** sequence-gap tracking (`coverage_gaps`: open → backfilled or lost; **done 2026-11-30**), connectivity sessions from status/LWT (**done 2026-11-21**, written by ingest), re-evaluation of dirty windows when late data arrives (done in the core: the processor re-checks every shipment that received readings), live and labelled **retroactive** alerts (**done 2026-11-30**: excursions, verdict changes, coverage gaps, and offline), minimum-duration and degree-minute excursion rules.
- **SENG564 audit workflow:** shipment verdicts (Not Flagged · Flagged · Incomplete / Unable to Verify · Flagged + Incomplete), reviewer outcomes (Concern Found / No Concern Found / Not Enough Information), append-only `audit_log` entries. **Done 2026-11-30:** verdicts (#22) and reviewer outcomes with `audit_log` entries (review endpoint, review card, and a Needs review filter).
- **API additions:** `/timeline`, `/alerts`, and review endpoints (all done 2026-11-30), CSV/PDF reports (QuestPDF, CsvHelper), SignalR live feed (`Cargo.Api/Hubs/LiveHub.cs`; **done 2026-11-30**), API authentication for review actions (**done 2026-11-30**: one shared write key, `X-Api-Key`, on every `POST`; no per-user accounts).
- **Ingest performance:** throughput and latency during a reconnect burst; batch-size tuning.
- **More testing:** broader Testcontainers coverage of ingest, processor and API (much of it added with each stretch PR).

**Dashboard**
- Fleet map (Leaflet + OSM tiles; **done 2026-11-30**), incident replay, alert feed and review flow (done 2026-11-30), report export, live updates over SignalR (done 2026-11-30).

**Evaluation**
- **Mode B2:** buffered with live-first replay.
- **Packet loss and jitter** with `tc netem`.
- **Proxy vs. sensor comparison:** apply SENG564's rule (station TMAX > 85°F or TMIN < 32°F) to NOAA-driven runs and compare with the in-truck verdict (`eval/src/coldchain_eval/proxy_vs_sensor.py`). Needs real NOAA data.

**Infrastructure**
- Prometheus + Grafana ops metrics (in `docker-compose.yml` already).
- A two-host or AWS IoT Core deployment. **Done differently (2026-11-30):** an Azure cloud edition on managed services (`scripts/azure/`, `docs/azure-deployment-plan.md`).

## 12. Decisions log

- 2026-10-19: Idea 1 selected; extends the SENG564 WVICBA platform.
- 2026-10-19: Single 8 vCPU / 16 GB VPS confirmed.
- 2026-10-19: REST API in C# (ASP.NET Core). Schema is SQL-first and shared.
- 2026-10-19: Weekly check-ins Wednesdays at 6 PM; sprints aligned to them.
- 2026-10-19: Ingest worker in C# (MQTTnet). Cloud side is .NET, device side is Python (simulator, buffer, evaluation). Sean leads the dashboard to balance the load.
- 2026-10-21: Cloud side moved from .NET 8 to .NET 10 LTS (.NET 8 support ends Nov 10, 2026, mid-project; .NET 10 is supported to Nov 2028). Packages use the newest stable release that is at least ~2 weeks old (`cloud/Directory.Packages.props`).
- 2026-10-23: Readings are linked to a shipment **by truck and time window** in the cloud, not stamped by the device: the simulator sends `shipment_id: null`, and no `cmd` topic contract is needed. A device-set `shipment_id` (seed data, ESP32) still wins when present. `readings` is append-only, so the link is a view (`shipment_readings`, migration V003), and a truck may have only one shipment in progress at a time.
- 2026-10-24: Proposal presentation is Wed Oct 28.
- 2026-10-28: Team confirmed as Sean and Leo. Plan restructured into four two-week sprints (Oct 14 – Dec 9) to match the proposal.
- 2026-10-28: Scope reduced. Leo writes the cloud side by hand to learn, so it is limited to ingestion, validation, persistence, duplicate prevention, a minimal read-only API, basic excursion detection and focused tests. No maps, simulated weather instead of real NOAA data, no alerts/verdicts/reviews/reports. Everything removed moved to §11.
- 2026-10-28: The API is read-only in the core. Shipments for scenarios are loaded with SQL; the `POST` shipment endpoints (from 2026-10-23) moved to stretch.
- 2026-10-28: Custom React dashboard (reduced) rather than Grafana. Temperatures stay °C in the data and API; the dashboard displays °F.
- 2026-10-28: Check-ins after the proposal are a presentation, a demo, or both; the format for each week is not fixed.
- 2026-11-16: No live final presentation on Dec 2. Nov 25 is the last live demo and presentation; the final documentation and a recorded demo and presentation video are due Dec 9.
- 2026-11-17: Excursion detection runs in `Cargo.Processor`, which re-checks each shipment that received readings every 15 seconds (PR #10). Readings are selected by `received_at`, so backfilled readings are checked when they arrive.
- 2026-11-30: The `POST` shipment endpoints (create, depart, arrive) were added. Migration V006 adds `shipments.lifecycle_changed_at` so the processor re-evaluates a shipment that departs or arrives without new readings.
- 2026-11-30: The processor raises alerts (V007): one per new excursion, critical for heat and freeze and marked retroactive when found only in buffered readings, plus a `verdict_changed` alert whenever a shipment's verdict or flags change. An excursion that later stops being detected is deleted and its alert kept, unlinked, as history (this replaces the earlier rule that an alert keeps its excursion). The dashboard has an Alerts page and acknowledge, which writes `audit_log`.
- 2026-11-30: The processor tracks coverage gaps (V008). Readings and device events share a seq counter per boot, so a gap is a seq missing from both. A hole is recorded once it has lasted 60 s (brief reordering between the two ingest workers never counts), then backfilled when all its messages arrive or lost after 10 minutes. Holes found more than an hour after the fact are skipped: before 2026-11-22 device events weren't stored, so on the VPS 1,463 of 1,488 historical holes are single seqs, mostly door events rather than lost readings. Tracking covers data from the deploy onward. Offline alerts come from recent offline connectivity sessions.
- 2026-11-30: Reviews: `POST /api/shipments/{id}/reviews` records a reviewer's outcome on an arrived shipment, behind the write key. `reviews` stays append-only, so a re-review adds a row and the latest outcome is copied to `shipments.review_outcome`, with an `audit_log` entry in the same statement. The dashboard's Needs review filter lists arrived shipments that are flagged or incomplete and have no review.
- 2026-11-30: Fleet map on the Trucks page: Leaflet with standard OpenStreetMap tiles (attributed; light use within the OSM tile policy), each truck at its latest reading's GPS position and colored by the same status rules as the table (now in `web/src/truckStatus.ts`), with a popup linking its in-transit shipment. No API change.
- 2026-11-30: Live updates: V009 triggers send Postgres NOTIFYs on stored readings (one per truck per transaction), raised or acknowledged alerts, and shipment changes the dashboard shows, whoever writes them, so ingest and the processor are unchanged. Cargo.Api's `LiveRelay` LISTENs and pushes batched events through `/hubs/live` (SignalR). The dashboard re-fetches on events, throttled per page, and keeps polling as a fallback.
- 2026-11-30: `GET /api/shipments/{id}/timeline` builds the bands and 1-minute series on the server (`TimelineBuilder`), with the same rules the browser used, and matched it exactly on every seeded trip. The shipment page now loads about 17 times less data, and live updates refresh an in-transit shipment every 5 s instead of 15 s.
- 2026-11-30: Cleanups from the PR #10 review. A seeded shipment is now one column, `shipments.seeded` (V010), instead of eleven checks written three ways. The shipment views bound the time window with `event_time < coalesce(arrived_at, 'infinity')` (V011), so both bounds use the index: loading a shipment's readings went from about 300 ms to under 5 ms. That fixed cost, not reloading history, was what the review's "reloads full history" item was paying. The processor's startup no longer prints database details, and the stale TODO headers are replaced.
- 2026-11-30: The Azure cloud edition is built (`scripts/azure/`, `docs/azure-deployment-plan.md`): Event Grid MQTT with certificates, PostgreSQL Flexible Server with TimescaleDB, and five Container Apps including the simulator. Images come from Azure Container Registry, built locally, because the repo is private and the free account can't run ACR Tasks. The database, broker, and apps run in Central US, because the account can't create PostgreSQL in East US. Ingest runs one replica. The VPS stays the primary stack and the one the evaluation runs on.

## 13. Open decisions

1. Expectations for report format and length.
