-- Faster shipment views (cleanup from the PR #10 review: "the processor reloads each
-- shipment's full history every cycle").
--
-- Measured on the VPS on 2026-11-30: loading one shipment's readings through
-- shipment_readings took about 300 ms whether the trip had 10 readings or 1,400. The
-- cost wasn't the history being reloaded but the time-window join: written as
--     event_time >= departed_at AND (arrived_at IS NULL OR event_time < arrived_at)
-- the OR hides the upper bound from the index, so every chunk after the departure was
-- walked (all the live fleet's readings since 2025 for an evaluation trip) and filtered.
-- With the upper bound as a plain comparison, both bounds go to the index: 328 ms became
-- 4.6 ms for an evaluation trip and 297 ms became 2.8 ms for SHIP-0005. Before switching,
-- the two forms returned identical rows (readings by identity hash, events by count) for
-- all 42 departed shipments on the VPS.
--
-- Only the window branches change; the views' columns and meaning are the same as V003.

CREATE OR REPLACE VIEW shipment_readings AS
SELECT r.shipment_id, 'device' AS linked_by,
       r.truck_id, r.boot_id, r.seq, r.event_time, r.sent_time, r.received_at, r.buffered,
       r.cargo_temp_c, r.ambient_temp_c, r.humidity_pct, r.light_lux, r.shock_g, r.door_open,
       r.lat, r.lon, r.speed_kph, r.heading, r.battery_pct, r.rssi_dbm, r.buffer_depth
FROM readings r
WHERE r.shipment_id IS NOT NULL
UNION ALL
SELECT s.shipment_id, 'window',
       r.truck_id, r.boot_id, r.seq, r.event_time, r.sent_time, r.received_at, r.buffered,
       r.cargo_temp_c, r.ambient_temp_c, r.humidity_pct, r.light_lux, r.shock_g, r.door_open,
       r.lat, r.lon, r.speed_kph, r.heading, r.battery_pct, r.rssi_dbm, r.buffer_depth
FROM shipments s
JOIN readings r ON r.truck_id = s.truck_id
               AND r.event_time >= s.departed_at
               AND r.event_time < coalesce(s.arrived_at, 'infinity')
WHERE r.shipment_id IS NULL
  AND s.departed_at IS NOT NULL;

CREATE OR REPLACE VIEW shipment_device_events AS
SELECT e.shipment_id, 'device' AS linked_by,
       e.truck_id, e.boot_id, e.seq, e.event_time, e.sent_time, e.received_at, e.buffered,
       e.event_type, e.value, e.detail
FROM device_events e
WHERE e.shipment_id IS NOT NULL
UNION ALL
SELECT s.shipment_id, 'window',
       e.truck_id, e.boot_id, e.seq, e.event_time, e.sent_time, e.received_at, e.buffered,
       e.event_type, e.value, e.detail
FROM shipments s
JOIN device_events e ON e.truck_id = s.truck_id
                    AND e.event_time >= s.departed_at
                    AND e.event_time < coalesce(s.arrived_at, 'infinity')
WHERE e.shipment_id IS NULL
  AND s.departed_at IS NOT NULL;
