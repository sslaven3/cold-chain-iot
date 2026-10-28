# Contracts

The three contracts that hold the Python device side and the C# cloud side together
(architecture doc, section 2). They are **co-owned**: change them only in a PR that both
sides review.

| Contract | Where | Producer | Consumers |
|---|---|---|---|
| SQL schema | [`../db/migrations/`](../db/migrations/) | `migrate` container | ingest, excursion detection, API, eval harness |
| MQTT payloads | `*.schema.json` here | `truck-sim` (and the optional ESP32, stretch) | `cargo-ingest` |
| REST API | `openapi/openapi.json` (generated); until then the draft in [`api-draft.md`](api-draft.md) | `Cargo.Api` via Swashbuckle | `web/`, eval harness |

`examples/` holds one valid payload per schema. Tests on **both** sides load them, so a
schema change that breaks either side fails CI.

## MQTT topics

All topics live under `wvicba/v1/trucks/{truck_id}/`. `truck_id` is also the truck's
MQTT username, and the broker ACL (`infra/mosquitto/acl`) only lets a truck publish to its
own subtree.

| Topic | QoS | Retained | Payload | Notes |
|---|---|---|---|---|
| `.../telemetry` | 1 | no | `telemetry.schema.json` | Periodic sample, default every 10 s of simulated time |
| `.../events` | 1 | no | `event.schema.json` | Door, boot (shock and power: stretch) |
| `.../status` | 1 | **yes** | `status.schema.json` | `online` on connect; Last Will publishes `offline` |

Cloud ingest subscribes to `wvicba/v1/trucks/+/#` at QoS 1. Stretch: a shared
subscription (`$share/ingest/wvicba/v1/trucks/+/#`) so 1–2 workers split the load, a
persistent session, and manual ack after the DB commit. No `cmd` downlink topic is
planned (decision 2026-10-23).

## Identity and ordering rules

- A reading is identified by `(truck_id, boot_id, seq)`. The database unique key is
  `(truck_id, boot_id, seq, event_time)` because TimescaleDB requires the time column in
  unique indexes.
- `seq` is shared by telemetry and events within a boot, so a gap in `seq` means data is
  lost or still buffered regardless of topic.
- Temperatures are °C on the wire, in the database and in the API.
- All logic orders by `event_time`, never arrival order. `received_at` is stamped by
  ingest; `received_at - event_time` is lateness.
- `buffered: true` means the message waited in the truck's store-and-forward buffer
  instead of going out on the first attempt. `sent_time` is the device clock at the
  gateway's send attempt. A message the MQTT client re-sends after a reconnect keeps its
  first `sent_time`, so measure delivery lateness with `received_at`, not `sent_time`.

## OpenAPI

`Cargo.Api` serves the live spec at `/swagger/v1/swagger.json`. Commit a snapshot to
`openapi/openapi.json` whenever the API changes so the React client can be regenerated
without a running server.
