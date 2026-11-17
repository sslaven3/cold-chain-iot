-- Builds the dashboard's mock API responses (web/src/mocks/*.json) from the dev seed.
-- Run by web/mocks/make-mocks.sh against a throwaway database; never against the VPS.
--
-- Each function returns exactly what one draft endpoint returns (contracts/api-draft.md),
-- so these are also reference queries for Cargo.Api.

CREATE SCHEMA mock;

CREATE FUNCTION mock.place(p_name text, p_zip text, p_lat float8, p_lon float8) RETURNS jsonb
LANGUAGE sql IMMUTABLE AS $$
    SELECT jsonb_build_object('name', p_name, 'zip', p_zip, 'lat', p_lat, 'lon', p_lon)
$$;

-- GET /api/trucks
CREATE FUNCTION mock.trucks() RETURNS jsonb LANGUAGE sql AS $$
    SELECT jsonb_agg(jsonb_build_object(
               'truckId', truck_id, 'carrierId', carrier_id, 'label', label,
               'refrigerated', refrigerated, 'createdAt', created_at) ORDER BY truck_id)
    FROM trucks
$$;

-- One ShipmentSummary
CREATE FUNCTION mock.summary(s shipments) RETURNS jsonb LANGUAGE sql AS $$
    SELECT jsonb_build_object(
        'shipmentId', s.shipment_id, 'batchId', s.batch_id, 'beerName', s.beer_name,
        'brewer', s.brewer, 'containerType', s.container_type,
        'carrierId', s.carrier_id, 'carrierName', c.name,
        'truckId', s.truck_id, 'refrigerated', t.refrigerated,
        'origin', mock.place(s.origin_name, s.origin_zip, s.origin_lat, s.origin_lon),
        'destination', mock.place(s.destination_name, s.destination_zip,
                                  s.destination_lat, s.destination_lon),
        'departedAt', s.departed_at, 'arrivedAt', s.arrived_at,
        'status', CASE WHEN s.departed_at IS NULL THEN 'scheduled'
                       WHEN s.arrived_at IS NULL THEN 'in_transit'
                       ELSE 'arrived' END,
        'verdict', s.verdict, 'flagTypes', to_jsonb(s.flag_types),
        'verdictUpdatedAt', s.verdict_updated_at, 'reviewOutcome', s.review_outcome,
        'excursionCount', (SELECT count(*) FROM excursions e WHERE e.shipment_id = s.shipment_id))
    FROM carriers c, trucks t
    WHERE c.carrier_id = s.carrier_id AND t.truck_id = s.truck_id
$$;

-- GET /api/shipments (newest first, scheduled at the top)
CREATE FUNCTION mock.shipments() RETURNS jsonb LANGUAGE sql AS $$
    SELECT jsonb_agg(mock.summary(s) ORDER BY s.departed_at DESC NULLS FIRST)
    FROM shipments s
$$;

-- GET /api/shipments/{id}
CREATE FUNCTION mock.shipment(p_id text) RETURNS jsonb LANGUAGE sql AS $$
    SELECT mock.summary(s) || jsonb_build_object(
        'profile', (SELECT jsonb_build_object(
                        'profileId', p.profile_id, 'name', p.name,
                        'minTempC', p.min_temp_c, 'maxTempC', p.max_temp_c,
                        'allowedMinutesOut', p.allowed_minutes_out,
                        'maxLightLux', p.max_light_lux, 'maxShockG', p.max_shock_g)
                    FROM product_profiles p WHERE p.profile_id = s.profile_id),
        'excursions', coalesce((SELECT jsonb_agg(jsonb_build_object(
                        'id', e.id, 'excursionType', e.excursion_type,
                        'startedAt', e.started_at, 'endedAt', e.ended_at,
                        'peakValue', round(e.peak_value::numeric, 1),
                        'degreeMinutes', round(e.degree_minutes::numeric, 1),
                        'detectedAt', e.detected_at, 'detection', e.detection,
                        'dataCompletenessPct', round(e.data_completeness_pct::numeric, 1))
                        ORDER BY e.started_at)
                    FROM excursions e WHERE e.shipment_id = s.shipment_id), '[]'),
        -- gaps in the boots that carried this shipment, inside its time window
        'coverageGaps', coalesce((SELECT jsonb_agg(jsonb_build_object(
                        'id', g.id, 'bootId', g.boot_id, 'seqFrom', g.seq_from,
                        'seqTo', g.seq_to, 'gapStartTime', g.gap_start_time,
                        'gapEndTime', g.gap_end_time, 'state', g.state,
                        'detectedAt', g.detected_at, 'resolvedAt', g.resolved_at)
                        ORDER BY g.gap_start_time)
                    FROM coverage_gaps g
                    WHERE g.truck_id = s.truck_id
                      AND g.gap_start_time >= s.departed_at
                      AND (s.arrived_at IS NULL OR g.gap_start_time < s.arrived_at)), '[]'),
        'reviews', coalesce((SELECT jsonb_agg(jsonb_build_object(
                        'id', r.id, 'outcome', r.outcome, 'reviewer', r.reviewer,
                        'notes', r.notes, 'createdAt', r.created_at) ORDER BY r.created_at)
                    FROM reviews r WHERE r.shipment_id = s.shipment_id), '[]'))
    FROM shipments s WHERE s.shipment_id = p_id
$$;

-- GET /api/shipments/{id}/timeline
-- Bands: 5 min, from departure to arrival (or now). First match wins: no readings at
-- all > an excursion overlaps it > every reading was buffered > safe.
CREATE FUNCTION mock.timeline(p_id text) RETURNS jsonb LANGUAGE sql AS $$
    WITH s AS (
        SELECT shipment_id, departed_at AS t0, coalesce(arrived_at, now()) AS t1
        FROM shipments WHERE shipment_id = p_id
    ),
    r AS (
        SELECT sr.event_time, sr.buffered, sr.door_open, sr.ambient_temp_c, p.cmin, p.cmax
        FROM shipment_readings sr
        CROSS JOIN LATERAL (SELECT min(v) AS cmin, max(v) AS cmax
                            FROM unnest(sr.cargo_temp_c) AS v) p
        WHERE sr.shipment_id = p_id
    ),
    bands AS (
        SELECT b AS start, b + interval '5 min' AS "end",
               CASE
                   WHEN count(r.event_time) = 0 THEN 'no_data'
                   WHEN EXISTS (SELECT 1 FROM excursions e
                                WHERE e.shipment_id = p_id
                                  AND e.started_at < b + interval '5 min'
                                  AND coalesce(e.ended_at, now()) >= b) THEN 'excursion'
                   WHEN bool_and(r.buffered) THEN 'backfilled'
                   ELSE 'safe'
               END AS state,
               count(r.event_time) AS readings,
               round(min(r.cmin)::numeric, 1) AS cargo_min,
               round(max(r.cmax)::numeric, 1) AS cargo_max
        FROM s
        CROSS JOIN generate_series(time_bucket('5 min', s.t0), s.t1 - interval '1 s',
                                   interval '5 min') AS b
        LEFT JOIN r ON r.event_time >= b AND r.event_time < b + interval '5 min'
        GROUP BY b
    ),
    series AS (
        SELECT time_bucket('1 min', event_time) AS t,
               round(min(cmin)::numeric, 1) AS cargo_min,
               round(max(cmax)::numeric, 1) AS cargo_max,
               round(avg(ambient_temp_c)::numeric, 1) AS ambient,
               bool_or(door_open) AS door_open,
               bool_and(buffered) AS buffered
        FROM r GROUP BY 1
    )
    SELECT jsonb_build_object(
        'shipmentId', s.shipment_id, 'from', s.t0,
        'to', CASE WHEN s.t0 IS NULL THEN NULL ELSE s.t1 END,
        'bucketMinutes', 5,
        'bands', coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'start', start, 'end', "end", 'state', state, 'readings', readings,
                    'cargoMinC', cargo_min, 'cargoMaxC', cargo_max) ORDER BY start)
                 FROM bands), '[]'),
        'series', coalesce((SELECT jsonb_agg(jsonb_build_object(
                    't', t, 'cargoMinC', cargo_min, 'cargoMaxC', cargo_max,
                    'ambientC', ambient, 'doorOpen', door_open, 'buffered', buffered)
                    ORDER BY t)
                 FROM series), '[]'))
    FROM s
$$;

-- GET /api/readings?shipmentId=...  (mock: the 10 minutes either side of SHIP-0005's
-- reconnect: buffered readings with their lateness, then live ones)
CREATE FUNCTION mock.readings(p_id text, p_from timestamptz, p_to timestamptz) RETURNS jsonb
LANGUAGE sql AS $$
    SELECT coalesce(jsonb_agg(jsonb_build_object(
        'shipmentId', r.shipment_id, 'linkedBy', r.linked_by,
        'truckId', r.truck_id, 'bootId', r.boot_id, 'seq', r.seq,
        'eventTime', r.event_time, 'sentTime', r.sent_time, 'receivedAt', r.received_at,
        'buffered', r.buffered,
        'cargoTempC', (SELECT jsonb_agg(round(v::numeric, 2)) FROM unnest(r.cargo_temp_c) v),
        'ambientTempC', round(r.ambient_temp_c::numeric, 2),
        'humidityPct', round(r.humidity_pct::numeric, 1),
        'lightLux', round(r.light_lux::numeric, 1), 'shockG', round(r.shock_g::numeric, 2),
        'doorOpen', r.door_open, 'lat', r.lat, 'lon', r.lon,
        'speedKph', round(r.speed_kph::numeric, 1), 'heading', round(r.heading::numeric),
        'batteryPct', round(r.battery_pct::numeric, 1), 'rssiDbm', round(r.rssi_dbm::numeric),
        'bufferDepth', r.buffer_depth) ORDER BY r.event_time), '[]')
    FROM shipment_readings r
    WHERE r.shipment_id = p_id AND r.event_time >= p_from AND r.event_time < p_to
$$;

-- GET /api/alerts (newest first)
CREATE FUNCTION mock.alerts() RETURNS jsonb LANGUAGE sql AS $$
    SELECT jsonb_agg(jsonb_build_object(
        'id', id, 'shipmentId', shipment_id, 'truckId', truck_id,
        'excursionId', excursion_id, 'alertType', alert_type, 'severity', severity,
        'retroactive', retroactive, 'message', message, 'raisedAt', raised_at,
        'acknowledgedAt', acknowledged_at, 'acknowledgedBy', acknowledged_by)
        ORDER BY raised_at DESC)
    FROM alerts
$$;
