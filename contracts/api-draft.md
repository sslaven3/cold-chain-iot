# REST API (dashboard ↔ Cargo.Api)

**Status (2026-11-30): every endpoint below exists and is deployed.** This page started as
the draft the dashboard was built against with mock data. It stays as the reference for
what the generated spec doesn't say: behavior, errors, the write key, live events, and the
timeline rules. Paths and request bodies are also in the OpenAPI snapshot,
[`openapi/openapi.json`](openapi/openapi.json).

- TypeScript types: [`web/src/api/types.ts`](../web/src/api/types.ts) (field-level comments)
- Reference SQL that builds every response from the database:
  [`web/mocks/export.sql`](../web/mocks/export.sql). It is also what generates the mock
  JSON, so the mocks and these queries can't drift apart.
- Example responses (from the dev seed): [`web/src/mocks/`](../web/src/mocks/)

## Conventions

- JSON in camelCase (ASP.NET Core's default `JsonSerializerDefaults.Web`).
- Timestamps are ISO 8601 in UTC (`2026-08-04T14:00:00+00:00` or `...Z`). The dashboard
  converts them to Eastern time for display.
- Absent values are `null`, not omitted. Empty lists are `[]`.
- Enum values are the database values as they are (`"Incomplete / Unable to Verify"`,
  `"in_transit"`, `"retroactive"`), so nothing gets translated twice.
- Errors: a non-2xx status. A missing shipment is `404`. Invalid input is `400` with an
  ASP.NET `ValidationProblem` whose `errors` are keyed by field (`beerName`, `origin.lat`,
  `at`). A change that conflicts with the shipment's state or its truck is `409`.
- Writes: every `POST` needs the API write key in an `X-Api-Key` header (`API_WRITE_KEY`
  in `.env`), since Caddy exposes `/api/*` publicly. A missing or wrong key is `401`; with
  no key configured on the server, writes are off and return `403`. `GET`s stay open.
- Shipment data comes from the V003 views (`shipment_readings`,
  `shipment_device_events`), never `readings.shipment_id` directly.

## Endpoints

The committed API was **read-only** (decision 2026-10-28). The three shipment `POST`
endpoints, the first stretch item, were added on 2026-11-30, so shipments can be created
and moved through their trip without SQL.

| Method and path | Returns | Due | Notes |
|---|---|---|---|
| `GET /api/health` | health check | exists | |
| `GET /api/trucks` | `Truck[]` | exists | |
| `GET /api/readings?shipmentId=&truckId=&from=&to=&limit=&order=&all=` | `Reading[]` | exists | Raw readings ordered by `eventTime`, newest first unless `order=asc`. `limit` is 1–1000 (default 100). `all=true` returns every reading with no limit; it needs a `shipmentId` and can't be combined with `limit`. `from`/`to` must be UTC, with `from` ≤ `to`. Invalid options return `400`. The temperature chart used to be built from this; it now comes from `/timeline`. |
| `GET /api/shipments` | `ShipmentSummary[]` | exists | Newest departure first, scheduled ones on top. Filtering is client-side (10–100 rows). |
| `GET /api/shipments/{id}` | `ShipmentDetail` | exists | Summary plus `profile`, `excursions`, `coverageGaps` (see Derived fields), and `reviews` (oldest first). |
| `POST /api/shipments` | `ShipmentDetail` (201) | exists | Body: `shipmentId` (optional, generated as `SHIP-XXXXXXXX` when missing; letters, digits, `.`, `_`, `-`), `batchId`, `beerName`, `brewer`, `containerType` (`can`, `bottle`, or `keg`), `packagingMaterial` (optional), `profileId`, `carrierId`, `truckId`, and `origin` and `destination` (`name` required; `zip`, `lat`, and `lon` optional). Starts `scheduled` with verdict `Pending`. Optional `departedAt` and `arrivedAt` (zoned, not in the future, arrival not before departure; an arrival needs a departure) record a trip that already happened in one step: departing in the past with `/depart` leaves the trip open-ended until `/arrive`, and an open-ended past trip overlaps the truck's later trips. `Location` is the new shipment's URL. A duplicate id, or a recorded trip overlapping another on the same truck, is `409`; an unknown profile, carrier, or truck is `400`. |
| `POST /api/shipments/{id}/depart` | `ShipmentDetail` | exists | Optional body `{ "at": "...Z" }`, default now. `at` must include a time zone and can't be more than 5 minutes in the future. `409` if the shipment already departed, or if its truck carries another shipment at that time (V003's one-shipment-per-truck constraint, SQLSTATE `23P01`). |
| `POST /api/shipments/{id}/arrive` | `ShipmentDetail` | exists | Same optional body. `409` if the shipment hasn't departed or already arrived; `400` if `at` is before the departure. |
| `POST /api/shipments/{id}/reviews` | `ShipmentDetail` (201) | exists | Body `{ "outcome": "Concern Found" \| "No Concern Found" \| "Not Enough Information", "reviewer": "...", "notes": "..." }` (reviewer 1–64 characters, notes optional, up to 2000). Only an arrived shipment can be reviewed (`409` otherwise). Reviews are append-only: a later review adds to the history, and its outcome becomes `reviewOutcome`. Each review writes an `audit_log` entry (actor = reviewer, entity `review`). |
| `GET /api/shipments/{id}/timeline` | `Timeline` | exists | 5-minute bands and a 1-minute temperature series, built on the server by `TimelineBuilder` with the rules below. About 17 times smaller than the trip's raw readings (42 KB vs. 729 KB for SHIP-0005). A scheduled shipment's is empty; an unknown shipment is `404`. |
| `GET /api/alerts?shipmentId=&unacknowledged=&limit=` | `Alert[]` | exists | Newest first. `limit` is 1–500 (default 100). The processor raises `excursion` alerts (critical for heat and freeze, `retroactive` when found only in buffered readings) and `verdict_changed` alerts (V007), `coverage_gap` alerts when a gap opens and when it's lost, and `offline` alerts from connectivity sessions (V008). |
| `POST /api/alerts/{id}/acknowledge` | `Alert` | exists | Body `{ "by": "name" }` (1–64 characters). Sets `acknowledgedAt` and `acknowledgedBy` and writes an `audit_log` entry. `404` for an unknown alert, `409` if it was already acknowledged. |

## Live updates

`/hubs/live` is a SignalR hub (`LiveHub`). Clients only listen. Cargo.Api's `LiveRelay`
LISTENs for Postgres NOTIFYs from V009's triggers and sends batches about every 0.5 s:

| Event | Payload | When |
|---|---|---|
| `readings` | `{ truckIds: string[] }` | Readings were stored for these trucks |
| `alerts` | `{ alerts: [{ alertId, shipmentId, truckId, action }] }` | An alert was raised or acknowledged (`action` is `raised` or `acknowledged`) |
| `shipments` | `{ shipmentIds: string[] }` | A shipment was created, or its verdict, flags, trip times, or review changed |

Events say what changed, not the new data: the dashboard re-fetches through the REST
endpoints above. It keeps polling as a fallback, so a missed event only delays a refresh.

Temperatures in every response are °C. The dashboard converts them to °F for display.

## Derived fields

- `status`: `scheduled` if `departedAt` is null, `in_transit` if `arrivedAt` is null,
  otherwise `arrived`.
- `carrierName`, `refrigerated`: joined in from `carriers` and `trucks`, so the list
  doesn't need extra calls.
- `excursionCount`: the number of excursions stored for the shipment, so the list can
  show it without fetching every shipment's detail.
- `coverageGaps` on a shipment: the gaps on its truck whose `gapStartTime` falls inside
  the shipment's window, oldest first. The processor records them (V008): a run of
  sequence numbers missing from both readings and device events (they share the counter)
  is `open` once it has lasted 60 s, then `backfilled` when every message arrives or
  `lost` if any are still missing 10 minutes later. Holes whose next message arrived
  over an hour before the processor saw them are skipped: before Nov 22, 2026 device
  events weren't stored, so those holes are mostly door events, not lost readings.

## Timeline rules

`GET /api/shipments/{id}/timeline` applies these rules on the server
(`Cargo.Data/Timelines/TimelineBuilder.cs`). Until 2026-11-30 the dashboard applied them
in the browser from `/api/readings`; on every seeded trip the two give identical bands and
series (average ambient differs by under 0.000002 °C, from float-to-double conversion).

`from` is `departedAt`; `to` is `arrivedAt`, or now while in transit. Both are null
(and the lists empty) for a scheduled shipment.

Each 5-minute band gets the **first** state that applies:

1. `no_data`: no readings in the band
2. `excursion`: an excursion overlaps the band
3. `backfilled`: every reading in the band arrived from the truck's buffer
4. `safe`

`series` has one point per minute that has readings: the coolest and warmest cargo probe,
average ambient, whether the door was open and whether everything was buffered. Minutes
without readings have no point, and the chart breaks the line there.

The "never a false safe" rule applies to the UI too: `no_data` is never drawn as safe,
and `Incomplete / Unable to Verify` is never shown in green.
