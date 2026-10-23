-- Links readings and device events to shipments (decision 2026-10-23, docs/architecture-and-plan.md).
--
-- The simulator sends shipment_id: null. A shipment is created through the API and its
-- depart/arrive actions set departed_at/arrived_at, so a reading belongs to the shipment
-- its truck was carrying at event_time. readings is append-only, so the link is a view,
-- not a column filled in later. A device-set shipment_id (seed data, ESP32) wins.
--
-- Query shipment data through these views, never through readings.shipment_id directly.

-- btree_gist lets an exclusion constraint mix = (truck_id) with && (time range).
CREATE EXTENSION IF NOT EXISTS btree_gist;

-- One shipment in progress per truck: the [departed_at, arrived_at) ranges of a truck's
-- shipments may not overlap. arrived_at NULL means still in transit (open-ended), so a
-- truck can't depart a second shipment until the first has arrived. Scheduled shipments
-- (departed_at NULL) are not checked.
ALTER TABLE shipments ADD CONSTRAINT shipments_one_in_progress_per_truck
    EXCLUDE USING gist (truck_id WITH =, tstzrange(departed_at, arrived_at, '[)') WITH &&)
    WHERE (departed_at IS NOT NULL);

-- The time-window branch looks readings up by truck and time.
CREATE INDEX readings_truck_time_idx ON readings (truck_id, event_time DESC);

-- linked_by: 'device' (the payload carried shipment_id) or 'window' (matched by truck and time).
CREATE VIEW shipment_readings AS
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
               AND (s.arrived_at IS NULL OR r.event_time < s.arrived_at)
WHERE r.shipment_id IS NULL
  AND s.departed_at IS NOT NULL;

-- Same rule for door, shock, boot and power events (shock excursions, incident replay).
CREATE VIEW shipment_device_events AS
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
                    AND (s.arrived_at IS NULL OR e.event_time < s.arrived_at)
WHERE e.shipment_id IS NULL
  AND s.departed_at IS NOT NULL;
