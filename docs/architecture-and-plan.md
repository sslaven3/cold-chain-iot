# Cold-Chain Shipment Monitor: Architecture & Plan (Draft v2)

SENG650 Group Project. Idea 1, extending the SENG564 WVICBA Shipment Quality Audit Platform.
Status: proposed (v3: C# REST API, single VPS confirmed, NOAA-driven ambient promoted to planned, schedule aligned to Wednesday check-ins; proposal presentation moved to Oct 28). Last updated 2026-10-24.

## 1. Concept

SENG564 flagged craft-beer shipments using NOAA weather at the pickup and destination points. That data was a proxy for the environment, not a measurement of the beer. SENG650 replaces the proxy with **in-truck sensor telemetry** sent over MQTT. The system also has to cope with what real trucks do: lose cellular coverage. Each truck gateway buffers readings while offline and uploads them after reconnecting. The cloud then deduplicates them, puts them in order, and rebuilds an accurate incident timeline.

Rules carried over from SENG564:
- **Never report a false "safe."** "Incomplete / Unable to Verify" carries over directly as **No Data**, which is a separate state from **Safe**.
- Thresholds stay configurable: heat above 85°F (29.4°C), freeze below 32°F (0°C). Light and shock are new.
- Review outcomes stay the same: Concern Found / No Concern Found / Not Enough Information.
- The audit trail is append-only. Sensor evidence cannot be edited.

Context note: most WVICBA carriers do **not** run refrigerated trucks. The failure scenarios are therefore heat soak (a truck parked in the sun), winter freeze, a door left open, and rough handling, rather than only a reefer failure.

## 2. Architecture (single VPS, 8 vCPU / 16 GB, Docker Compose)

```
┌──────────────────────────── field_net ────────────────────────────┐
│ truck-sim ×12–15 (Python, one container or process per truck)     │
│  • sensor models: cargo temp ×2, ambient, humidity, light, shock, │
│    door, GPS, battery, RSSI                                       │
│  • ambient provider: synthetic OR real NOAA GHCN-D for WV routes  │
│  • thermal model: cargo temp lags ambient + solar gain + door     │
│  • store-and-forward buffer (SQLite), monotonic seq + boot_id     │
│  • "modem" toggle + fault injector, ground-truth log              │
│  • sim-control API (demo/evaluation scenario runner)              │
└───────────────────────────────┬───────────────────────────────────┘
                                │ MQTT over TLS, QoS 1, persistent session, LWT
┌───────────────────────────────▼──────────── cloud_net ────────────┐
│ Mosquitto 2 (per-truck credentials + ACLs, retained status)       │
│        │  $share/ingest/wvicba/v1/trucks/+/#                      │
│        ▼                                                          │
│ ingest-worker ×1–2 (C# .NET Worker Service + MQTTnet):            │
│        validate → batch INSERT                                    │
│        ON CONFLICT DO NOTHING (counts duplicates) → NOTIFY        │
│        ▼                                                          │
│ PostgreSQL 16 + TimescaleDB (readings hypertable, shipments, ...) │
│        ▲  LISTEN                                                  │
│ processor (C# BackgroundService): excursions, gaps, verdicts,     │
│        live and                                                   │
│        retroactive alerts; re-evaluates windows when late data    │
│        arrives                                                    │
│        ▼                                                          │
│ REST API (ASP.NET Core / C#, Npgsql + Dapper): shipments,         │
│        timelines, excursions, alerts, reviews, reports (CSV/PDF), │
│        SignalR live feed, OpenAPI/Swagger                         │
│        ▼                                                          │
│ Web dashboard (React + Leaflet/OSM map), responsive for mobile    │
│ Caddy (TLS reverse proxy) · Prometheus + Grafana (ops metrics)    │
└───────────────────────────────────────────────────────────────────┘
```

Why a single VPS:
- Faster to set up.
- One system clock makes alert-delay and latency measurements exact, with no NTP skew between hosts.
- Network cuts are reproducible. They can be done in the simulator (modem toggle) for the experiments, or for real with `docker network disconnect` / `tc netem` on field_net for the demo.
- A two-host or AWS IoT Core deployment remains a late stretch goal.

Ingest writes straight to Postgres, not through REST. The REST API is the read/write interface for people and the UI.

**Mixed languages (Python + C#).** Each service runs in its own container, so the language is a per-service choice. Three contracts hold the system together, and they live in the repo:
1. **SQL-first schema** in `db/migrations/*.sql`, applied by a one-shot `migrate` container. No EF Core migrations, because TimescaleDB hypertables need raw SQL anyway. Neither language owns the schema.
2. **MQTT payload JSON Schema** (`contracts/telemetry.schema.json`), used by the simulator and ingest worker.
3. **OpenAPI spec**, generated by the C# API through Swashbuckle. The React client and the evaluation harness generate or validate against it.

**Decided:** the whole cloud side is .NET and the device side is Python. The language boundary sits at the MQTT broker, which is also where the device/cloud boundary sits.

Suggested .NET solution layout (`cloud/Cargo.sln`):
- `Cargo.Data`: shared models + Dapper repositories (Npgsql)
- `Cargo.Ingest`: Worker Service, MQTTnet subscriber → batched writes
- `Cargo.Processor`: Worker Service (or a hosted service inside the API) for excursions, gaps, verdicts, alerts
- `Cargo.Api`: ASP.NET Core REST + SignalR + reports
- `Cargo.Tests`: xUnit + Testcontainers (real Postgres/Timescale + Mosquitto)

Ingest correctness notes for MQTTnet:
- **Clean session off.** Use a persistent session (CleanSession = false / v5 session expiry) with QoS 1 and a shared subscription `$share/ingest/wvicba/v1/trucks/+/#`, so the broker queues messages while the worker restarts.
- **Acknowledge after commit.** Turn off auto-acknowledge and acknowledge each message only after its database transaction commits. A crash then causes redelivery, which the unique key turns into a duplicate that is counted but not stored, instead of a lost reading.
- **Batching.** Buffer in a `Channel<T>` and flush every N messages or every T ms. Write the batch with a multi-row `INSERT ... SELECT FROM unnest(@arrays) ON CONFLICT DO NOTHING` (or COPY into a staging table, then `INSERT ... ON CONFLICT`). The affected-row count minus the batch size gives the duplicate count for `ingest_stats`.
- **Validation.** Check against the telemetry JSON Schema (e.g., JsonSchema.Net). Send invalid messages to a `rejected_messages` table instead of dropping them silently.
- **Notify.** After commit, `NOTIFY readings_ingested` with the truck and time range so the processor can re-evaluate dirty windows.

## 3. Telemetry

**Topics**
- `wvicba/v1/trucks/{truck_id}/telemetry`: periodic sample (default every 10 s of simulated time)
- `wvicba/v1/trucks/{truck_id}/events`: door open/close, shock spike, power/boot
- `wvicba/v1/trucks/{truck_id}/status`: retained message, `online` or `offline`; the LWT publishes `offline`
- `wvicba/v1/trucks/{truck_id}/cmd`: downlink for threshold/profile and sample-rate config (optional)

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
Light matters for bottled beer (light-struck "skunking"), shock for agitation and damage, and RSSI/battery explain *why* data is missing.

## 4. Data model (PostgreSQL + TimescaleDB)

- `carriers`, `trucks`, `devices`
- `product_profiles`: min/max °C, allowed minutes outside range, light and shock limits (e.g., cans, bottles, kegs)
- `shipments`: batch, beer, brewer, container, profile, truck, origin/destination, departed/arrived, verdict, review outcome
- `readings` (hypertable): the columns above, plus `received_at`; unique on `(truck_id, boot_id, seq, event_time)`
- `device_events`: door, shock, boot
- `connectivity_sessions`: online/offline intervals from status/LWT
- `coverage_gaps`: sequence-number gaps per truck. State moves open → backfilled or lost.
- `excursions`: type, start/end, peak, degree-minutes, `detected_at`, detection = live or retroactive, data completeness %
- `alerts`, `reviews`, `audit_log` (append-only), `ingest_stats` (received / stored / duplicate / late counts)

**Shipment verdicts** (SENG564 terms): Not Flagged · Flagged (Heat / Freeze / Light / Shock) · Incomplete / Unable to Verify · Flagged + Incomplete.

**Timeline states per interval:** Safe · Excursion · No Data · Backfilled (arrived late).

## 5. Key correctness mechanisms

- **Idempotency:** QoS 1 guarantees at-least-once delivery, so duplicates are expected. The unique key plus `ON CONFLICT DO NOTHING` stores each reading once, and every duplicate is counted.
- **Ordering:** all logic runs on device `event_time`, never arrival order. The gap between `received_at` and `event_time` measures lateness.
- **Gap detection:** a missing sequence range means data was lost or is still in transit. Heartbeat silence plus the LWT means the truck is offline. Neither is ever treated as safe.
- **Late-data re-evaluation:** an insert into an already-evaluated window marks it dirty, and the processor recomputes that shipment's excursions and verdict. Anything found this way raises a retroactive alert labelled as such.
- **Excursion rule:** out of range for at least N minutes (from the profile), plus cumulative degree-minutes. Rules only, no ML.
- **Replay policy (experiment variable):** FIFO backlog vs. live-first with backlog trickled in behind.

## 6. Evaluation

Seeded scenarios run identically under each mode and are scored against the simulator's ground-truth log.
- **Mode A:** upload only while connected (QoS 0, no buffer).
- **Mode B:** buffered store-and-forward (QoS 1, FIFO replay).
- **Mode B2:** buffered with live-first replay.
- **Variables:** outage length (1, 5, 15, 60 min sim time), when the failure starts relative to the outage, number of trucks, packet loss/jitter (netem).
- **Metrics:** lost readings %, duplicates received vs. stored, alert delay (failure start → alert), time to rebuild the timeline after reconnect, excursion detection recall, false "safe" intervals (target 0), ingest throughput and latency during a reconnect burst.
- **Proxy vs. sensor comparison (ties back to SENG564).** For each NOAA-driven run, apply SENG564's rule (station TMAX > 85°F or TMIN < 32°F at origin and destination) and compare its verdict with the in-truck sensor verdict. Report agreement, misses (proxy said safe but cargo exceeded, e.g., a parked truck under solar load) and false alarms.

### NOAA-driven ambient (planned, Weeks 3–4)
- **Routes:** 3–4 real WV delivery routes (e.g., Morgantown → Charleston, Wheeling → Huntington, Martinsburg → Beckley). Road geometry is fetched once from OSRM or the Google Routes API and stored as GeoJSON, so GPS positions follow real roads.
- **Dates:** real historical days within the last 5 years (matching SENG564's scope rule), including a summer heat day, a winter freeze day and a mild control day.
- **Data:** GHCN-D daily TMAX/TMIN from `s3://noaa-ghcn-pds` for stations nearest each route segment. A diurnal curve (minimum around sunrise, maximum around 3 PM) interpolates hourly ambient temperature. Optional upgrade: NOAA ISD/Global Hourly observations instead of interpolation.
- **Offline-first:** a fetch script writes `sim/data/noaa/*.csv` into the repo, so demos and evaluation runs never depend on a live NOAA call.
- **Pluggable:** the simulator has an `AmbientProvider` interface from Week 1 (synthetic first, NOAA added later). If NOAA work slips, nothing else breaks.

### Stretch: real hardware "truck" (optional, mainly for learning)
A cheap physical device that publishes the **same telemetry payload** to the same Mosquitto broker, so it appears on the dashboard next to the simulated trucks. Not required for the project; nothing depends on it.

| Part | Stands in for | Approx. cost* |
|---|---|---|
| ESP32 dev board (often 2–3 packs) | Truck gateway (Wi-Fi + MQTT) | $6–10 each |
| DS18B20 waterproof probe | Cargo temperature probe | $2–4 each |
| SHT31 or BME280 breakout | Ambient temperature + humidity | $5–10 |
| BH1750 | Light (bottle light-strike) | $2–4 |
| MPU6050 | Shock / handling | $3–5 |
| Reed switch + magnet | Door open/close | $1–2 |
| NEO-6M GPS module | GPS (needs sky view) | $8–15 |
| Breadboard + jumper wires | Wiring | ~$10 |

\*Typical Amazon/AliExpress ranges; check current listings. A starter kit (ESP32 + DS18B20 + SHT31) is about $20; the full kit is about $40–60 per person.

- **No-code alternative:** Shelly H&T Gen3 ($40.99 at us.shelly.com, Oct 2026). Battery-powered temperature/humidity sensor with native MQTT. Temperature and humidity only.
- **Firmware options:** ESPHome (YAML config, built-in MQTT) is the easiest start. For custom firmware, use ESP-IDF `esp-mqtt` or `arduino-mqtt`. Avoid PubSubClient, which only publishes at QoS 0, while the design relies on QoS 1.
- **Useful experiments:**
  1. **Calibrate the thermal model:** put the DS18B20 in a cooler or case of cans, in a parked car on a sunny day or in a freezer. Fit the simulator's cargo time constant (tau) and solar gain to the real heating and cooling curves.
  2. **Real store-and-forward:** drop the Wi-Fi hotspot, buffer readings to flash (LittleFS), reconnect, and watch the backlog replay through the same ingest and dedup path.
- **Earliest timing:** after the Nov 4 check-in, once the ingest path and payload schema are stable.

## 7. Schedule (presentation Wed Dec 2, report Wed Dec 9)

The proposal presentation is Wed Oct 28. Each Wednesday after it is a follow-up presentation and demo at the 6 PM check-in, and sprints run Wednesday to Wednesday between them. Each check-in has a demo goal.

| Check-in | Sprint work | Demo at check-in |
|---|---|---|
| **Wed Oct 28** | Idea, architecture, plan, roles; VPS + Docker + repo; Compose with Mosquitto, Timescale, migrate; schema v1 + dev seed; simulator v1 (synthetic ambient) | **Proposal presentation:** problem, architecture diagram, demo scenario, schedule. Optional short preview of what already runs (simulator publishing, Swagger, dashboard on mock data) |
| **Wed Nov 4** | Ingest worker; C# API (`/health`, `/trucks`, `/readings`, shipments); 12+ trucks; store-and-forward buffer, seq/boot_id, idempotent ingest, LWT/heartbeat, outage tooling | First demo: simulated trucks publishing and rows landing in Postgres, Swagger UI live; then cut a truck's link, reconnect, show 0 lost / 0 duplicates stored and the duplicate counter |
| **Wed Nov 11** | Processor: excursions, gaps, verdicts, late re-evaluation, live and retroactive alerts; NOAA routes + ambient data; dashboard v1 (fleet map); **UI decision locked** | Heat soak injected during an outage, detected retroactively after reconnect, trucks moving on real WV roads |
| **Wed Nov 18** | Dashboard: shipment timeline (Safe/Excursion/No Data/Backfilled), incident replay, review flow, CSV/PDF export; evaluation harness first runs | Full demo scenario end to end + first Mode A vs. B numbers |
| **Wed Nov 25** (day before Thanksgiving; may be light or async) | **Feature freeze.** Full evaluation matrix (runs unattended), proxy vs. sensor comparison, TLS/auth hardening | Results charts, demo rehearsal |
| **Wed Dec 2** | Polish, slides, rehearsal | **Final presentation** |
| Wed Dec 9 | Report writing, final figures | **Final report due** |

## 8. Team splits

The core split is by language, which is also the device/cloud boundary: **Sean owns the device side (Python) and the infrastructure; Leo owns the cloud side (C# / .NET).** The SQL schema, payload schema and OpenAPI contract are co-owned.

- **2 people:**
  - Sean: VPS/Docker/Caddy/CI, truck simulator + thermal model + NOAA routes, store-and-forward buffer + fault injection, evaluation harness + results analysis, **React dashboard lead**. Owning the dashboard balances the load, since the cloud side carries three services.
  - Leo: ingest worker (MQTTnet), processor (excursions, gaps, verdicts, alerts), REST API + SignalR, CSV/PDF reports, .NET tests.
- **3 people:** as above, except the third person takes the React dashboard (map, timeline, incident replay, review flow) and Grafana. Sean picks up more of the evaluation and NOAA proxy-vs-sensor analysis.
- **4 people:** as with 3, except the fourth takes the processor + alerts + reports (in C# if comfortable, otherwise by pairing), so Leo focuses on ingest + API.

Current team: **Sean and Leo**. Names for any additional members will be added here.

Everyone writes tests for their own component and a section of the report.

## 9. Stack

- **Device side and evaluation (Python 3.12):** paho-mqtt/aiomqtt, SQLite buffer, pandas for NOAA prep and results, psycopg 3 (read-only, for scoring evaluation runs against the DB).
- **Cloud side (C# / .NET 10 LTS):** MQTTnet 5 (ingest), Worker Services, ASP.NET Core, Npgsql + Dapper (better than EF Core for time-series SQL), Swashbuckle (OpenAPI), SignalR, QuestPDF + CsvHelper for reports, xUnit + Testcontainers for integration tests.
- **Infrastructure:** Mosquitto 2, PostgreSQL 16 + TimescaleDB, Caddy, Prometheus + Grafana, Docker Compose, GitHub + Actions.
- **UI:** React + Vite + Leaflet (OSM tiles) + Recharts, `@microsoft/signalr` client.

## 10. Decisions log

- 2026-10-19: Idea 1 selected; extends the SENG564 WVICBA platform.
- 2026-10-19: Single 8 vCPU / 16 GB VPS confirmed.
- 2026-10-19: REST API in C# (ASP.NET Core). Schema is SQL-first and shared.
- 2026-10-19: NOAA-driven ambient promoted from stretch to planned (falls back to synthetic).
- 2026-10-19: Weekly check-ins Wednesdays at 6 PM; sprints aligned to them.
- 2026-10-19: Ingest worker in C# (MQTTnet). Cloud side is .NET (ingest, processor, API), device side is Python (simulator, buffer, evaluation). Sean leads the dashboard to balance the load.
- 2026-10-19: Team confirmed so far: Sean (device side + infra) and Leo (cloud side, C#).
- 2026-10-19: Added optional stretch: ESP32-based hardware "truck" (or Shelly H&T) for learning and thermal-model calibration.
- 2026-10-21: Cloud side moved from .NET 8 to .NET 10 LTS (.NET 8 support ends Nov 10, 2026, mid-project; .NET 10 is supported to Nov 2028). Packages use the newest stable release that is at least ~2 weeks old (`cloud/Directory.Packages.props`).
- 2026-10-23: Shipments are created through the REST API (called by the web UI), with depart/arrive actions that set `departed_at`/`arrived_at`. Readings are linked to a shipment **by truck and time window** in the cloud, not stamped by the device: the simulator keeps sending `shipment_id: null`, and no `cmd` topic contract is needed. A device-set `shipment_id` (seed data, ESP32) still wins when present. `readings` is append-only, so the link is a view (`shipment_readings`, migration V003), and a truck may have only one shipment in progress at a time.
- 2026-10-24: Proposal presentation is Wed Oct 28 (not Oct 21). The Wednesdays after it are follow-up presentations and demos. The ingest worker and the C# API skeleton, planned for an Oct 28 demo, are now due for the first demo on Nov 4, alongside the store-and-forward demo. Later check-ins are unchanged.

## 11. Open decisions

1. Final team size (needed before the Oct 28 proposal presentation).
2. Custom dashboard vs. Grafana-only (lock by Nov 11). The SENG564 Figma Make prototype could seed the UI.
3. Whether the Nov 25 check-in is held (Thanksgiving week).
4. Expectations for report format and length.
