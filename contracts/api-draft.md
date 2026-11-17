# REST API draft (dashboard ↔ Cargo.Api)

**Status: draft for review by both sides.** The dashboard is being built against these
shapes with mock data. When `Cargo.Api` implements an endpoint, Swashbuckle's
`openapi/openapi.json` becomes the source of truth; anything that differs from this page
gets settled in that PR, and this page is deleted once every endpoint exists.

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
- Errors: a non-2xx status. A missing shipment is `404`.
- Shipment data comes from the V003 views (`shipment_readings`,
  `shipment_device_events`), never `readings.shipment_id` directly.

## Endpoints

The committed API is **read-only** (decision 2026-10-28). Shipments for scenarios are
loaded with SQL, not created through the API.

| Method and path | Returns | Due | Notes |
|---|---|---|---|
| `GET /api/health` | health check | exists | |
| `GET /api/trucks` | `Truck[]` | exists | |
| `GET /api/readings?shipmentId=&truckId=&from=&to=&limit=&order=&all=` | `Reading[]` | exists | Raw readings ordered by `eventTime`, newest first unless `order=asc`. `limit` is 1–1000 (default 100). `all=true` returns every reading with no limit; it needs a `shipmentId` and can't be combined with `limit`. `from`/`to` must be UTC, with `from` ≤ `to`. Invalid options return `400`. The dashboard's temperature chart is built from this. |
| `GET /api/shipments` | `ShipmentSummary[]` | exists | Newest departure first, scheduled ones on top. Filtering is client-side (10–100 rows). |
| `GET /api/shipments/{id}` | `ShipmentDetail` | exists | Summary plus `profile` and `excursions`. `coverageGaps` and `reviews` are `[]` until their stretch features exist. |

Stretch endpoints (not committed). The three shipment `POST` endpoints are the first to
pick up; until then shipments are loaded with SQL.

| Method and path | Returns | Notes |
|---|---|---|
| `GET /api/shipments/{id}/timeline` | `Timeline` | 5-minute bands plus a 1-minute temperature series, computed on the server |
| `GET /api/alerts?shipmentId=&unacknowledged=` | `Alert[]` | Newest first |
| `POST /api/shipments` | `ShipmentDetail` (201) | Body: the summary's editable fields; `verdict` starts as `Pending` |
| `POST /api/shipments/{id}/depart` | `ShipmentDetail` | Sets `departedAt`. `409` if the truck already has a shipment in progress (SQLSTATE `23P01` from V003's constraint). |
| `POST /api/shipments/{id}/arrive` | `ShipmentDetail` | Sets `arrivedAt` |

Temperatures in every response are °C. The dashboard converts them to °F for display.

## Derived fields

- `status`: `scheduled` if `departedAt` is null, `in_transit` if `arrivedAt` is null,
  otherwise `arrived`.
- `carrierName`, `refrigerated`: joined in from `carriers` and `trucks`, so the list
  doesn't need extra calls.
- `excursionCount`: the number of excursions stored for the shipment, so the list can
  show it without fetching every shipment's detail.
- `coverageGaps` on a shipment: the gaps on its truck whose `gapStartTime` falls inside
  the shipment's window.

## Timeline rules

In the committed scope the dashboard applies these rules itself, from `/api/readings`
and the shipment's `excursions`; the `/timeline` endpoint is stretch.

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
