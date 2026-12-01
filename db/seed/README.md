# Development seed data: a tour of the schema

`dev_seed.sql` loads a small, internally consistent dataset so every service has
something to read before the real pipeline produces data. This page uses that dataset to
explain the schema in [`../migrations/V001__schema_v1.sql`](../migrations/V001__schema_v1.sql):
what each table is for, which service writes it, and queries to run against it.

> **Scope note (updated 2026-11-30):** the seed covers the full schema, including tables
> that only stretch features write (architecture doc §11). Most of those features now
> exist: the processor writes `excursions`, verdicts, `coverage_gaps`, and `alerts`; ingest
> writes `device_events` and `connectivity_sessions`; and the API writes `shipments`,
> `reviews`, and `audit_log` entries. Only `ingest_stats` and `rejected_messages` are
> still written by nothing but the seed. Seeded shipments are marked `seeded = true`
> (V010), and the processor never changes their excursions or verdicts.

## Loading and resetting

- It loads automatically when `SEED_DEV_DATA=true` in `.env` (the default in
  `.env.example`). The `migrate` container applies it after the migrations.
- It is applied **once**: it skips itself if `SHIP-0001` already exists.
- To reload it after changing the file, or to get rid of it:
  `docker compose down -v` (deletes **all** data), set `SEED_DEV_DATA`, then `up` again.
- Dates are in the past and boot ids start with `seed`, so seed rows never collide
  with the live simulator (which streams `TRK-01`… with `shipment_id: null`).
- Open a SQL prompt with:
  `docker compose exec timescaledb psql -U coldchain -d coldchain`
  (or connect DBeaver/pgAdmin to `localhost:5432`).

The data is generated with the simulator's thermal model, and the excursions are
**derived** from the readings using each product profile's limits. So the verdicts,
excursions, gaps and alerts agree with each other, and CI checks that they do
(`cloud/tests/Cargo.Tests/SeedTests.cs`).

## The ten shipments

| Shipment | Verdict | Story | Best for exploring |
|---|---|---|---|
| SHIP-0001 | Not Flagged | Mild October day, complete data | the "happy path" |
| SHIP-0002 | Flagged (heat) | Cans soak above 29.4 °C at a sunny lunch stop | live excursion, review, audit |
| SHIP-0003 | Flagged (freeze) | Pre-dawn January loading and drive, about -2 °C | freeze rule, "No Concern Found" |
| SHIP-0004 | Incomplete / Unable to Verify | 40 min of readings lost in an outage | `coverage_gaps` state `lost` |
| SHIP-0005 | Flagged (heat), **retroactive** | Heat soak *during* a 90 min outage, found after backfill | the headline demo scenario |
| SHIP-0006 | Flagged + Incomplete (light) | Bottle truck's door left open 35 min, then data lost | light rule, combined verdict |
| SHIP-0007 | Flagged (shock) | Keg hit twice (pothole, dropped at unload) | `device_events` shock, per-impact excursions |
| SHIP-0008 | Pending, in transit | Readings up to the moment the seed ran | live/fleet views |
| SHIP-0009 | Pending, scheduled | Not departed, no readings | empty states in the UI |
| SHIP-0010 | Not Flagged (reefer) | Same 34 °C day as SHIP-0002, but a refrigerated truck | proxy vs. sensor |

## How the tables fit together

```
carriers ─< trucks ─< devices                    product_profiles (limits per container)
              │                                          │
              └──────────────< shipments >───────────────┘
                                   │  verdict, flag_types, review_outcome
     ┌──────────────┬──────────────┼───────────────┬───────────────┐
  readings     device_events   excursions ─< alerts            reviews
  (hypertable)  (door, shock,  (derived from                   (append-only)
                 boot, power)   readings)
     │
     └─ keyed by (truck_id, boot_id, seq): connectivity_sessions, coverage_gaps

  audit_log (append-only), ingest_stats, rejected_messages: operational record
```

### Which readings belong to a shipment: `shipment_readings`

The live simulator sends `shipment_id: null`: a truck doesn't know what it's carrying.
A shipment is created through the API, and its depart/arrive actions set `departed_at`
and `arrived_at`. A reading belongs to the shipment its truck was carrying at
`event_time`. Because `readings` is append-only, that link can't be written back into
the table, so migration V003 provides it as views:

| View | Rows | `linked_by` |
|---|---|---|
| `shipment_readings` | every reading, tagged with its `shipment_id` | `device` if the payload carried a `shipment_id` (seed data, ESP32), otherwise `window`: same truck, `departed_at <= event_time < arrived_at` (or still in transit) |
| `shipment_device_events` | the same for door, shock, boot and power events | same rule |

**Always query shipment data through these views**, never `readings.shipment_id`, or
everything the live simulator sends will be missing. Readings outside every shipment
(a parked truck, a truck with nothing booked) appear in neither view but stay in
`readings`.

For the window rule to be unambiguous, **a truck carries one shipment at a time**: the
constraint `shipments_one_in_progress_per_truck` rejects a departure (SQLSTATE `23P01`)
that would overlap another shipment on the same truck, including one still in transit.
Scheduled shipments (`departed_at` null) are not checked, and back-to-back is fine (the
next one may depart at the moment the last one arrived).

| Table | Written by | What it holds | Seed rows |
|---|---|---|---|
| `carriers`, `trucks`, `devices` | migration V002 + seed | the fleet; a truck id is also its MQTT username | 3 / 16 / 17 |
| `product_profiles` | migration V002 | limits per container: 0–29.4 °C, minutes allowed outside, light and shock limits | 3 |
| `shipments` | API | one delivery: what, which truck, route, verdict, review outcome; at most one in progress per truck | 10 |
| `readings` | **ingest** | every telemetry sample; TimescaleDB hypertable, unique on `(truck_id, boot_id, seq, event_time)` | ~8,700 |
| `device_events` | **ingest** | door, shock, boot, power; shares the `seq` counter with readings | 29 |
| `connectivity_sessions` | **ingest** (status/LWT topic) | online/offline intervals per truck | 15 |
| `coverage_gaps` | **processor** | missing `seq` ranges: `open` → `backfilled` or `lost` | 3 |
| `excursions` | **processor** | out-of-range episodes with peak, degree-minutes, live/retroactive | 6 |
| `alerts` | **processor** | excursion, coverage gap, offline, and verdict-change alerts; acknowledged by a person (API) | 12 |
| `reviews` | API | the reviewer's outcome and notes; append-only | 4 |
| `audit_log` | everyone | who did what, when; append-only (UPDATE/DELETE raise an error) | 43 |
| `ingest_stats` | ingest (stretch; seed only so far) | received / stored / duplicates / late per time window | 27 |
| `rejected_messages` | ingest (stretch; seed only so far) | payloads that failed validation, kept instead of dropped | 5 |

Points that are easy to miss:

- **Readings have no foreign keys**, on purpose: ingest must never fail a batch over
  reference data. An unknown truck is a validation failure that goes to
  `rejected_messages`.
- **`seq` is per `boot_id`**, shared by readings and events. A gap in `seq` means data
  was lost or is still buffered, whichever topic it was on.
- **A shipment's readings come from `shipment_readings`**, not `readings.shipment_id`
  (see above).
- **Order by `event_time`, never by arrival.** `received_at - event_time` is lateness.
  `buffered = true` means the reading waited in the truck's buffer.
- **"Incomplete" is never "Not Flagged".** Missing data can't prove the beer was safe.
- **Evidence can't be edited.** `readings` reject UPDATE, `reviews` and `audit_log`
  reject UPDATE and DELETE.

## Queries to try

**1. The shipment list (dashboard).**

```sql
SELECT shipment_id, beer_name, container_type, truck_id, origin_name, destination_name,
       departed_at, verdict, flag_types, review_outcome
FROM shipments ORDER BY departed_at DESC NULLS FIRST;
```

**2. A shipment timeline in 5-minute bands: Safe / Excursion / No Data / Backfilled.**
This is roughly what `GET /api/shipments/{id}/timeline` returns (it's built in C# by
`TimelineBuilder`, with the rules in `contracts/api-draft.md`). TimescaleDB's
`time_bucket` does the bucketing. Try it on SHIP-0004 to see `No Data`.

```sql
WITH s AS (SELECT * FROM shipments WHERE shipment_id = 'SHIP-0005'),
buckets AS (
    SELECT b FROM s, generate_series(time_bucket('5 min', s.departed_at),
                                     s.arrived_at - interval '1 s', interval '5 min') AS b
)
SELECT b.b AS bucket,
       CASE
           WHEN count(r.*) = 0 THEN 'No Data'
           WHEN EXISTS (SELECT 1 FROM excursions e, s
                        WHERE e.shipment_id = s.shipment_id
                          AND e.started_at < b.b + interval '5 min'
                          AND e.ended_at >= b.b) THEN 'Excursion'
           WHEN bool_and(r.buffered) THEN 'Backfilled'
           ELSE 'Safe'
       END AS state,
       round(max(GREATEST(r.cargo_temp_c[1], r.cargo_temp_c[2]))::numeric, 1) AS cargo_max_c,
       count(r.*) AS readings
FROM buckets b
LEFT JOIN shipment_readings r ON r.shipment_id = 'SHIP-0005'
                    AND r.event_time >= b.b AND r.event_time < b.b + interval '5 min'
GROUP BY b.b ORDER BY b.b;
```

Expected for SHIP-0005: `Safe` until 15:15, `Backfilled` while the truck was offline,
then `Excursion` from 15:40, peaking at about 39.7 °C.

**3. The headline scenario, step by step (SHIP-0005).**

```sql
SELECT 'connectivity' AS what, state AS detail, started_at AS at
FROM connectivity_sessions WHERE boot_id = 'seed0005'
UNION ALL SELECT 'coverage_gap', format('seq %s-%s %s', seq_from, seq_to, state), detected_at
FROM coverage_gaps WHERE boot_id = 'seed0005'
UNION ALL SELECT 'excursion start', excursion_type, started_at
FROM excursions WHERE shipment_id = 'SHIP-0005'
UNION ALL SELECT 'excursion found', detection, detected_at
FROM excursions WHERE shipment_id = 'SHIP-0005'
UNION ALL SELECT 'alert', message, raised_at
FROM alerts WHERE shipment_id = 'SHIP-0005'
ORDER BY at;
```

The truck goes offline (Last Will at 15:15:45), the cargo crosses 29.4 °C at 15:44 while
nobody can see it, the truck reconnects at 16:45, the gap is detected, and the excursion
is found **retroactively** from the backfilled readings about 20 s later.

**4. Idempotent ingest: a QoS 1 redelivery is a no-op.**

```sql
INSERT INTO readings (truck_id, boot_id, seq, event_time, sent_time, buffered,
                      cargo_temp_c, door_open)
SELECT truck_id, boot_id, seq, event_time, sent_time, true, cargo_temp_c, door_open
FROM readings WHERE boot_id = 'seed0005' AND seq = 500
ON CONFLICT DO NOTHING;      -- INSERT 0 0: counted as a duplicate, not stored
```

**5. Ingest health.**

```sql
SELECT sum(received) AS received, sum(stored) AS stored, sum(duplicates) AS duplicates,
       sum(late) AS late
FROM ingest_stats;
SELECT received_at, topic, reason FROM rejected_messages ORDER BY received_at;
```

**6. The audit trail can't be rewritten.**

```sql
SELECT at, actor, entity, action, details FROM audit_log
WHERE entity_id = 'SHIP-0002' OR details->>'shipment_id' = 'SHIP-0002' ORDER BY at;

UPDATE audit_log SET actor = 'someone' WHERE id = 1;
-- ERROR:  audit_log is append-only (UPDATE rejected)
```

**7. Proxy vs. sensor (the SENG564 comparison).** On the same 34 °C day, SENG564's NOAA
rule (TMAX > 85 °F) would flag both shipments. The in-truck sensors flag only the
unrefrigerated one.

```sql
SELECT s.shipment_id, t.refrigerated,
       round(max(r.ambient_temp_c)::numeric, 1) AS ambient_max_c,
       round(max(GREATEST(r.cargo_temp_c[1], r.cargo_temp_c[2]))::numeric, 1) AS cargo_max_c,
       s.verdict
FROM shipments s JOIN trucks t USING (truck_id) JOIN shipment_readings r USING (shipment_id)
WHERE s.shipment_id IN ('SHIP-0002', 'SHIP-0010')
GROUP BY s.shipment_id, t.refrigerated, s.verdict;
```

## Changing the seed

`dev_seed.sql` is plain SQL: helper functions in a temporary `dev_seed` schema (dropped
at the end), then `dev_seed.run()`. To add a scenario, add a `dev_seed.trip(...)` call
with a list of phases (park / drive / unload, ambient, sun, door, shock, outage) and a
`dev_seed.shipment(...)` call. Excursions, alerts and audit entries follow
automatically. Run the .NET tests afterwards: `SeedTests` fails if a verdict doesn't
match the data.
