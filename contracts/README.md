# Contracts

The three contracts that hold the Python device side and the C# cloud side together
(architecture doc, section 2). They are **co-owned**: change them only in a PR that both
sides review.

| Contract | Where | Producer | Consumers |
|---|---|---|---|
| SQL schema | [`../db/migrations/`](../db/migrations/) | `migrate` container | ingest, excursion detection, API, eval harness |
| MQTT payloads | `*.schema.json` here | `truck-sim` (and the optional ESP32, stretch) | `cargo-ingest` |
| REST API | [`api-draft.md`](api-draft.md) (behavior, errors, live events) and the generated [`openapi/openapi.json`](openapi/openapi.json) (paths and request bodies) | `Cargo.Api` via Swashbuckle | `web/`, eval harness |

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

Cloud ingest subscribes to `wvicba/v1/trucks/+/#` at QoS 1 with a persistent session,
and acknowledges each message only after its database commit. The code's default is a
shared subscription (`$share/ingest/wvicba/v1/trucks/+/#`), which Azure Event Grid uses;
the VPS uses the plain filter because Mosquitto 2.0 drops `$share` subscriptions on a
broker restart. No `cmd` downlink topic is planned (decision 2026-10-23).

On the VPS, trucks and ingest log in on port 8883 with X.509 client certificates, and the
certificate's CN is the username the ACL checks; port 1883 keeps passwords for tools.
On Azure, Event Grid applies the same rule with client groups and topic spaces
(`docs/azure-deployment-plan.md`).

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
`openapi/openapi.json` whenever the API changes. The current snapshot was taken from the
VPS on 2026-11-30 (main at `e2573df`). It lists the paths, parameters, and request
bodies, but not the `X-Api-Key` header; the minimal API declares a response type only for `/api/trucks`, so the response shapes are in
[`web/src/api/types.ts`](../web/src/api/types.ts) and [`api-draft.md`](api-draft.md).
`/api/health` is left out of the spec.
