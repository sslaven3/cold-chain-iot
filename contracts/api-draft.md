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

| Method and path | Returns | Sprint | Notes |
|---|---|---|---|
| `GET /api/trucks` | `Truck[]` | exists | |
| `GET /api/shipments` | `ShipmentSummary[]` | Nov 4 | Newest departure first, scheduled ones on top. Filtering is client-side for now (10–100 rows). |
| `GET /api/shipments/{id}` | `ShipmentDetail` | Nov 4 | Summary plus `profile`, `excursions`, `coverageGaps`, `reviews` |
| `GET /api/shipments/{id}/timeline` | `Timeline` | Nov 18 | 5-minute bands plus a 1-minute temperature series |
| `GET /api/readings?shipmentId=&truckId=&from=&to=&limit=` | `Reading[]` | Nov 4 | Raw readings ordered by `eventTime`; `limit` caps the result |
| `GET /api/alerts?shipmentId=&unacknowledged=` | `Alert[]` | Nov 11 | Newest first |
| `POST /api/shipments` | `ShipmentDetail` (201) | Nov 4 | Body: the summary's editable fields; `verdict` starts as `Pending` |
| `POST /api/shipments/{id}/depart` | `ShipmentDetail` | Nov 4 | Sets `departedAt` (now, or a given time). `409` if the truck already has a shipment in progress (SQLSTATE `23P01` from V003's constraint). |
| `POST /api/shipments/{id}/arrive` | `ShipmentDetail` | Nov 4 | Sets `arrivedAt` |

The `POST` bodies aren't drafted yet; the dashboard forms will come after the read side.

## Derived fields

- `status`: `scheduled` if `departedAt` is null, `in_transit` if `arrivedAt` is null,
  otherwise `arrived`.
- `carrierName`, `refrigerated`: joined in from `carriers` and `trucks`, so the list
  doesn't need extra calls.
- `coverageGaps` on a shipment: the gaps on its truck whose `gapStartTime` falls inside
  the shipment's window.

## Timeline rules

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
