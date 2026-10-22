-- Development / initial-testing seed data. NOT a migration.
--
-- Applied by db/migrate.sh after the migrations, only when SEED_DEV_DATA=true, and only
-- once (it skips itself if SHIP-0001 exists). Reset with `docker compose down -v`.
--
-- Ten shipments that cover every verdict and the project's key scenarios:
--   SHIP-0001  Not Flagged                    mild October day, complete data
--   SHIP-0002  Flagged (heat), live           heat soak while parked at a lunch stop
--   SHIP-0003  Flagged (freeze)               winter pre-dawn loading and drive
--   SHIP-0004  Incomplete / Unable to Verify  40 min of readings lost in an outage
--   SHIP-0005  Flagged (heat), retroactive    heat soak DURING an outage, found after backfill
--   SHIP-0006  Flagged + Incomplete (light)   bottle door left open, then readings lost
--   SHIP-0007  Flagged (shock)                keg hit twice (pothole, dropped at unload)
--   SHIP-0008  Pending, in transit            readings up to the moment the seed ran
--   SHIP-0009  Pending, scheduled             not departed yet, no readings
--   SHIP-0010  Not Flagged, reefer            same heat day as SHIP-0002: NOAA proxy would
--                                             flag it, the in-truck sensor does not
--
-- Readings come from the same first-order thermal model as the simulator, so curves are
-- realistic. Excursions are DERIVED from the readings with each product profile's limits,
-- so verdicts, excursions, alerts and gaps are consistent with each other.
-- Everything uses past dates and boot ids starting with "seed", so it never collides with
-- the live simulator. Brewers, beers and reviewers are fictional.

CREATE SCHEMA IF NOT EXISTS dev_seed;

CREATE OR REPLACE FUNCTION dev_seed.city(p_name text, OUT lat double precision,
                                         OUT lon double precision, OUT zip text)
LANGUAGE sql IMMUTABLE STRICT AS $$
    SELECT c.lat, c.lon, c.zip
    FROM (VALUES
        ('Morgantown',  39.6295, -79.9559, '26505'),
        ('Charleston',  38.3498, -81.6326, '25301'),
        ('Wheeling',    40.0640, -80.7209, '26003'),
        ('Huntington',  38.4192, -82.4452, '25701'),
        ('Martinsburg', 39.4562, -77.9639, '25401'),
        ('Beckley',     37.7782, -81.1882, '25801'),
        ('Parkersburg', 39.2667, -81.5615, '26101'),
        ('Clarksburg',  39.2806, -80.3445, '26301'),
        ('Fairmont',    39.4851, -80.1426, '26554'),
        ('Elkins',      38.9262, -79.8467, '26241'),
        ('Lewisburg',   37.8018, -80.4456, '24901')
    ) AS c(name, lat, lon, zip)
    WHERE c.name = p_name
$$;

CREATE OR REPLACE FUNCTION dev_seed.event(p_truck text, p_boot text, p_seq bigint,
                                          p_at timestamptz, p_shipment text, p_type text,
                                          p_value double precision, p_detail text)
RETURNS void LANGUAGE sql AS $$
    INSERT INTO device_events (truck_id, boot_id, seq, event_time, sent_time, received_at,
                               buffered, shipment_id, event_type, value, detail)
    VALUES (p_truck, p_boot, p_seq, p_at, p_at, p_at + (0.15 + 0.6 * random()) * interval '1 s',
            false, p_shipment, p_type, p_value, p_detail)
$$;

-- One trip: readings every 10 s, device events, connectivity sessions and coverage gaps.
-- p_phases is a JSON array of phases, each:
--   {"min": 30, "mode": "park" | "drive" | "unload", "ambient": 31.0,
--    "solar": 0.8,            -- 0..1 sun load (parked trucks soak 1.6x more)
--    "setpoint": 3.0,         -- reefer: cargo is held at this temperature instead
--    "door": true,            -- door open (unload always has the door open)
--    "shock": 14.0,           -- impact (g) at the first sample of the phase
--    "gap": "lost" | "backfilled"}   -- modem outage; backfilled = replayed live-first
-- Returns the time the trip ended.
CREATE OR REPLACE FUNCTION dev_seed.trip(
    p_shipment text, p_truck text, p_boot text, p_start timestamptz,
    p_origin text, p_dest text, p_cargo0 double precision, p_phases jsonb,
    p_drive_total_min int DEFAULT NULL,   -- planned driving time if the trip is unfinished
    p_in_transit boolean DEFAULT false,
    p_tau_min double precision DEFAULT 90)
RETURNS timestamptz LANGUAGE plpgsql AS $$
DECLARE
    v_o record;
    v_d record;
    v_ph jsonb;
    v_i int;
    v_n int;
    v_t timestamptz := p_start;
    v_seq bigint := 0;
    v_drive_total_s double precision;
    v_driven_s double precision := 0;
    v_frac double precision := 0;
    v_c1 double precision := p_cargo0;
    v_c2 double precision := p_cargo0 + 0.3;
    v_amb double precision;
    v_target double precision;
    v_tau_s double precision;
    v_mode text;
    v_gap text;
    v_door boolean;
    v_door_was boolean := false;
    v_speed double precision;
    v_heading double precision;
    v_shock double precision;
    v_sent timestamptz;
    v_online_since timestamptz := p_start;
    v_gap_seq_from bigint;
    v_gap_t0 timestamptz;
    v_reconnect timestamptz;
    v_backlog int;
    v_battery double precision := 100;
BEGIN
    SELECT * INTO STRICT v_o FROM dev_seed.city(p_origin);
    SELECT * INTO STRICT v_d FROM dev_seed.city(p_dest);
    v_drive_total_s := 60 * coalesce(p_drive_total_min,
        (SELECT sum((x->>'min')::int) FROM jsonb_array_elements(p_phases) AS x
         WHERE x->>'mode' = 'drive'));
    v_heading := degrees(atan2(
        sin(radians(v_d.lon - v_o.lon)) * cos(radians(v_d.lat)),
        cos(radians(v_o.lat)) * sin(radians(v_d.lat))
            - sin(radians(v_o.lat)) * cos(radians(v_d.lat)) * cos(radians(v_d.lon - v_o.lon))));
    v_heading := v_heading - 360 * floor(v_heading / 360);

    v_seq := v_seq + 1;
    PERFORM dev_seed.event(p_truck, p_boot, v_seq, v_t, p_shipment, 'boot', NULL,
                           'boot_id ' || p_boot);

    FOR v_ph IN SELECT x FROM jsonb_array_elements(p_phases) AS x LOOP
        v_mode := v_ph->>'mode';
        v_gap := v_ph->>'gap';
        v_door := v_mode = 'unload' OR coalesce((v_ph->>'door')::boolean, false);
        v_n := (v_ph->>'min')::int * 6;

        IF v_gap IS NOT NULL THEN
            v_gap_seq_from := v_seq + 1;
            v_gap_t0 := v_t;
            v_reconnect := v_t + v_n * interval '10 s';
            v_backlog := 0;
            -- The broker notices ~45 s in (1.5 x keepalive) and publishes the Last Will
            INSERT INTO connectivity_sessions (truck_id, boot_id, state, started_at, ended_at, source)
            VALUES (p_truck, p_boot, 'online', v_online_since, v_t, 'status'),
                   (p_truck, p_boot, 'offline', v_t + interval '45 s', v_reconnect, 'lwt');
            v_online_since := v_reconnect;
        END IF;

        IF v_door IS DISTINCT FROM v_door_was THEN
            v_seq := v_seq + 1;
            PERFORM dev_seed.event(p_truck, p_boot, v_seq, v_t, p_shipment,
                                   CASE WHEN v_door THEN 'door_open' ELSE 'door_close' END,
                                   NULL, NULL);
            v_door_was := v_door;
        END IF;

        FOR v_i IN 0 .. v_n - 1 LOOP
            IF v_mode = 'drive' THEN
                v_driven_s := v_driven_s + 10;
                v_frac := least(1.0, v_driven_s / v_drive_total_s);
                v_speed := 70 + 15 * random();
            ELSE
                v_speed := 0;
            END IF;

            v_amb := (v_ph->>'ambient')::double precision + (random() - 0.5) * 0.6;
            IF v_ph ? 'setpoint' THEN
                v_target := (v_ph->>'setpoint')::double precision;
                v_tau_s := 20 * 60;
            ELSE
                v_target := v_amb + 12 * coalesce((v_ph->>'solar')::double precision, 0)
                                * CASE WHEN v_mode = 'drive' THEN 1.0 ELSE 1.6 END;
                v_tau_s := CASE WHEN v_door THEN 15 ELSE p_tau_min END * 60;
            END IF;
            -- Exact first-order lag over one 10 s step (same model as sim/thermal.py)
            v_c1 := v_target + (v_c1 - v_target) * exp(-10 / v_tau_s);
            v_c2 := v_target + 0.4 + (v_c2 - v_target - 0.4) * exp(-10 / (v_tau_s * 1.15));

            v_shock := CASE WHEN v_mode = 'drive' THEN 0.2 + 0.4 * random()
                            ELSE 0.02 + 0.1 * random() END;
            IF v_i = 0 AND v_ph ? 'shock' THEN
                v_shock := (v_ph->>'shock')::double precision;
                v_seq := v_seq + 1;
                PERFORM dev_seed.event(p_truck, p_boot, v_seq, v_t, p_shipment, 'shock',
                                       v_shock, NULL);
            END IF;
            v_battery := greatest(5, v_battery - 0.004);
            v_seq := v_seq + 1;

            IF v_gap = 'lost' THEN       -- sampled, never delivered
                v_t := v_t + interval '10 s';
                CONTINUE;
            END IF;
            IF v_gap = 'backfilled' THEN
                -- Live-first replay: the first live reading arrives at reconnect, the
                -- backlog trickles in behind it.
                v_sent := v_reconnect + interval '2 s' + v_backlog * interval '50 ms';
                v_backlog := v_backlog + 1;
            ELSE
                v_sent := v_t;
            END IF;

            INSERT INTO readings (truck_id, boot_id, seq, event_time, sent_time, received_at,
                                  buffered, shipment_id, cargo_temp_c, ambient_temp_c,
                                  humidity_pct, light_lux, shock_g, door_open, lat, lon,
                                  speed_kph, heading, battery_pct, rssi_dbm, buffer_depth)
            VALUES (p_truck, p_boot, v_seq, v_t, v_sent,
                    v_sent + (0.15 + 0.6 * random()) * interval '1 s',
                    v_gap IS NOT NULL, p_shipment,
                    ARRAY[round((v_c1 + (random() - 0.5) * 0.2)::numeric, 2),
                          round((v_c2 + (random() - 0.5) * 0.2)::numeric, 2)]::real[],
                    round(v_amb::numeric, 2),
                    round(least(95, greatest(20, 65 - (v_amb - 15) * 1.2))::numeric, 1),
                    CASE WHEN v_door THEN round((320 + 60 * random())::numeric, 1) ELSE 0.5 END,
                    round(v_shock::numeric, 3), v_door,
                    round((v_o.lat + (v_d.lat - v_o.lat) * v_frac)::numeric, 6),
                    round((v_o.lon + (v_d.lon - v_o.lon) * v_frac)::numeric, 6),
                    round(v_speed::numeric, 1), round(v_heading::numeric, 1),
                    round(v_battery::numeric, 1),
                    CASE WHEN v_gap IS NULL THEN round(-70 - 20 * random()) END,
                    CASE WHEN v_gap = 'backfilled' THEN v_n - v_i - 1 ELSE 0 END);
            v_t := v_t + interval '10 s';
        END LOOP;

        IF v_gap IS NOT NULL THEN
            INSERT INTO coverage_gaps (truck_id, boot_id, seq_from, seq_to, gap_start_time,
                                       gap_end_time, state, detected_at, resolved_at)
            VALUES (p_truck, p_boot, v_gap_seq_from, v_seq, v_gap_t0 - interval '10 s', v_t,
                    v_gap, v_reconnect + interval '1 s',
                    CASE v_gap
                        WHEN 'lost' THEN v_reconnect + interval '15 min'   -- gave up waiting
                        ELSE v_reconnect + interval '3 s' + v_backlog * interval '50 ms'
                    END);
        END IF;
    END LOOP;

    IF v_door_was THEN
        v_seq := v_seq + 1;
        PERFORM dev_seed.event(p_truck, p_boot, v_seq, v_t, p_shipment, 'door_close', NULL, NULL);
    END IF;
    INSERT INTO connectivity_sessions (truck_id, boot_id, state, started_at, ended_at, source)
    VALUES (p_truck, p_boot, 'online', v_online_since,
            CASE WHEN p_in_transit THEN NULL ELSE v_t END, 'status');
    RETURN v_t;
END;
$$;

CREATE OR REPLACE FUNCTION dev_seed.shipment(
    p_id text, p_batch text, p_beer text, p_brewer text, p_container text,
    p_packaging text, p_profile text, p_truck text, p_origin text, p_dest text,
    p_departed timestamptz, p_arrived timestamptz, p_verdict text, p_flags text[],
    p_review text)
RETURNS void LANGUAGE sql AS $$
    INSERT INTO shipments (shipment_id, batch_id, beer_name, brewer, container_type,
                           packaging_material, profile_id, carrier_id, truck_id,
                           origin_name, origin_zip, origin_lat, origin_lon,
                           destination_name, destination_zip, destination_lat, destination_lon,
                           departed_at, arrived_at, verdict, flag_types, verdict_updated_at,
                           review_outcome, created_at)
    SELECT p_id, p_batch, p_beer, p_brewer, p_container, p_packaging, p_profile, t.carrier_id,
           p_truck, p_origin, o.zip, o.lat, o.lon, p_dest, d.zip, d.lat, d.lon,
           p_departed, p_arrived, p_verdict, p_flags,
           CASE WHEN p_verdict <> 'Pending' THEN p_arrived END, p_review,
           coalesce(p_departed, date_trunc('minute', now())) - interval '1 day'
    FROM trucks t, dev_seed.city(p_origin) o, dev_seed.city(p_dest) d
    WHERE t.truck_id = p_truck
$$;

CREATE OR REPLACE FUNCTION dev_seed.run() RETURNS void LANGUAGE plpgsql AS $$
DECLARE
    v_start timestamptz;
    v_end timestamptz;
BEGIN
    IF EXISTS (SELECT 1 FROM shipments WHERE shipment_id = 'SHIP-0001') THEN
        RAISE NOTICE 'dev seed: already applied, skipping';
        RETURN;
    END IF;
    PERFORM setseed(0.56);   -- same data on every fresh database

    -- ------------------------------------------------------------- extra fleet
    INSERT INTO trucks (truck_id, carrier_id, label, refrigerated)
    VALUES ('TRK-16', 'mountain-haul', 'Reefer truck (comparison)', true);
    INSERT INTO devices (device_id, truck_id, kind, firmware) VALUES
        ('SIM-16',   'TRK-16', 'simulated', NULL),
        ('ESP32-01', 'TRK-15', 'esp32',     'esphome 2026.9.0');   -- hardware stretch goal

    -- ---------------------------------------------------------------- trips
    v_start := '2026-10-06T13:00:00Z';
    v_end := dev_seed.trip('SHIP-0001', 'TRK-01', 'seed0001', v_start, 'Morgantown', 'Charleston', 6,
        '[{"min": 20,  "mode": "park",   "ambient": 14, "solar": 0.3},
          {"min": 150, "mode": "drive",  "ambient": 17, "solar": 0.4},
          {"min": 15,  "mode": "unload", "ambient": 18, "solar": 0.3}]');
    PERFORM dev_seed.shipment('SHIP-0001', 'BW-2026-041', 'River Trail Pale Ale',
        'Blackwater Brewing Co.', 'can', 'aluminum', 'can-std', 'TRK-01',
        'Morgantown', 'Charleston', v_start, v_end, 'Not Flagged', '{}', NULL);

    v_start := '2026-07-15T15:00:00Z';
    v_end := dev_seed.trip('SHIP-0002', 'TRK-04', 'seed0002', v_start, 'Huntington', 'Beckley', 4,
        '[{"min": 15, "mode": "park",   "ambient": 31, "solar": 0.8},
          {"min": 80, "mode": "drive",  "ambient": 33, "solar": 0.2},
          {"min": 60, "mode": "park",   "ambient": 34, "solar": 0.7},
          {"min": 40, "mode": "drive",  "ambient": 33, "solar": 0.2},
          {"min": 15, "mode": "unload", "ambient": 32, "solar": 0.6}]');
    PERFORM dev_seed.shipment('SHIP-0002', 'KK-2026-077', 'Summer Haze Wheat',
        'Kanawha Kettle Brewing', 'can', 'aluminum', 'can-std', 'TRK-04',
        'Huntington', 'Beckley', v_start, v_end, 'Flagged', '{heat}', 'Concern Found');

    v_start := '2026-01-21T11:00:00Z';
    v_end := dev_seed.trip('SHIP-0003', 'TRK-02', 'seed0003', v_start, 'Elkins', 'Martinsburg', 8,
        '[{"min": 30,  "mode": "park",   "ambient": -14, "solar": 0.0},
          {"min": 150, "mode": "drive",  "ambient": -4,  "solar": 0.1},
          {"min": 15,  "mode": "unload", "ambient": -3,  "solar": 0.1}]');
    PERFORM dev_seed.shipment('SHIP-0003', 'AR-2026-003', 'Allegheny Amber',
        'Allegheny Ridge Beer Co.', 'bottle', 'glass', 'bottle-std', 'TRK-02',
        'Elkins', 'Martinsburg', v_start, v_end, 'Flagged', '{freeze}', 'No Concern Found');

    v_start := '2026-09-10T14:00:00Z';
    v_end := dev_seed.trip('SHIP-0004', 'TRK-05', 'seed0004', v_start, 'Wheeling', 'Huntington', 4,
        '[{"min": 15, "mode": "park",   "ambient": 20, "solar": 0.3},
          {"min": 90, "mode": "drive",  "ambient": 23, "solar": 0.2},
          {"min": 40, "mode": "drive",  "ambient": 24, "solar": 0.2, "gap": "lost"},
          {"min": 70, "mode": "drive",  "ambient": 24, "solar": 0.2},
          {"min": 15, "mode": "unload", "ambient": 24, "solar": 0.3}]');
    PERFORM dev_seed.shipment('SHIP-0004', 'TV-2026-118', 'Tygart Lager',
        'Tygart Valley Brewhouse', 'can', 'aluminum', 'can-std', 'TRK-05',
        'Wheeling', 'Huntington', v_start, v_end, 'Incomplete / Unable to Verify', '{}',
        'Not Enough Information');

    v_start := '2026-08-04T14:00:00Z';
    v_end := dev_seed.trip('SHIP-0005', 'TRK-07', 'seed0005', v_start, 'Morgantown', 'Charleston', 4,
        '[{"min": 15, "mode": "park",   "ambient": 29, "solar": 0.6},
          {"min": 60, "mode": "drive",  "ambient": 31, "solar": 0.2},
          {"min": 90, "mode": "park",   "ambient": 33, "solar": 0.9, "gap": "backfilled"},
          {"min": 90, "mode": "drive",  "ambient": 32, "solar": 0.2},
          {"min": 15, "mode": "unload", "ambient": 31, "solar": 0.4}]');
    PERFORM dev_seed.shipment('SHIP-0005', 'CR-2026-052', 'Cheat River IPA',
        'Cheat River Fermentation Works', 'can', 'aluminum', 'can-std', 'TRK-07',
        'Morgantown', 'Charleston', v_start, v_end, 'Flagged', '{heat}', NULL);

    v_start := '2026-08-19T13:00:00Z';
    v_end := dev_seed.trip('SHIP-0006', 'TRK-06', 'seed0006', v_start, 'Morgantown', 'Clarksburg', 4,
        '[{"min": 15, "mode": "park",   "ambient": 22, "solar": 0.3},
          {"min": 25, "mode": "drive",  "ambient": 24, "solar": 0.2},
          {"min": 35, "mode": "park",   "ambient": 25, "solar": 0.0, "door": true},
          {"min": 20, "mode": "drive",  "ambient": 25, "solar": 0.2, "gap": "lost"},
          {"min": 10, "mode": "drive",  "ambient": 25, "solar": 0.2},
          {"min": 10, "mode": "unload", "ambient": 25, "solar": 0.3}]');
    PERFORM dev_seed.shipment('SHIP-0006', 'BW-2026-055', 'Canaan Valley Saison',
        'Blackwater Brewing Co.', 'bottle', 'glass', 'bottle-std', 'TRK-06',
        'Morgantown', 'Clarksburg', v_start, v_end, 'Flagged + Incomplete', '{light}', NULL);

    v_start := '2026-09-24T15:00:00Z';
    v_end := dev_seed.trip('SHIP-0007', 'TRK-08', 'seed0007', v_start, 'Clarksburg', 'Parkersburg', 4,
        '[{"min": 15, "mode": "park",   "ambient": 18, "solar": 0.3},
          {"min": 40, "mode": "drive",  "ambient": 20, "solar": 0.2},
          {"min": 1,  "mode": "drive",  "ambient": 20, "solar": 0.2, "shock": 14.2},
          {"min": 45, "mode": "drive",  "ambient": 21, "solar": 0.2},
          {"min": 10, "mode": "unload", "ambient": 21, "solar": 0.3, "shock": 12.6}]');
    PERFORM dev_seed.shipment('SHIP-0007', 'TV-2026-121', 'Valley Kolsch',
        'Tygart Valley Brewhouse', 'keg', 'stainless steel', 'keg-std', 'TRK-08',
        'Clarksburg', 'Parkersburg', v_start, v_end, 'Flagged', '{shock}', 'Concern Found');

    -- In transit "now": readings stop at the moment the seed ran
    v_start := date_trunc('minute', now()) - interval '95 min';
    PERFORM dev_seed.trip('SHIP-0008', 'TRK-13', 'seed0008', v_start, 'Martinsburg', 'Morgantown', 4,
        '[{"min": 15, "mode": "park",  "ambient": 16, "solar": 0.3},
          {"min": 80, "mode": "drive", "ambient": 18, "solar": 0.2}]',
        p_drive_total_min => 180, p_in_transit => true);
    PERFORM dev_seed.shipment('SHIP-0008', 'BW-2026-061', 'River Trail Pale Ale',
        'Blackwater Brewing Co.', 'can', 'aluminum', 'can-std', 'TRK-13',
        'Martinsburg', 'Morgantown', v_start, NULL, 'Pending', '{}', NULL);

    PERFORM dev_seed.shipment('SHIP-0009', 'AR-2026-019', 'Allegheny Amber',
        'Allegheny Ridge Beer Co.', 'bottle', 'glass', 'bottle-std', 'TRK-14',
        'Beckley', 'Lewisburg', NULL, NULL, 'Pending', '{}', NULL);

    v_start := '2026-07-15T17:00:00Z';
    v_end := dev_seed.trip('SHIP-0010', 'TRK-16', 'seed0010', v_start, 'Charleston', 'Huntington', 3,
        '[{"min": 15, "mode": "park",   "ambient": 34, "setpoint": 3},
          {"min": 75, "mode": "drive",  "ambient": 35, "setpoint": 3},
          {"min": 15, "mode": "unload", "ambient": 33, "setpoint": 3}]');
    PERFORM dev_seed.shipment('SHIP-0010', 'KK-2026-078', 'Summer Haze Wheat',
        'Kanawha Kettle Brewing', 'can', 'aluminum', 'can-std', 'TRK-16',
        'Charleston', 'Huntington', v_start, v_end, 'Not Flagged', '{}', NULL);

    -- ------------------------------------------------------------ excursions
    -- Temperature and light: readings outside the profile's limits for at least
    -- allowed_minutes_out. Detected live, or retroactively when the qualifying readings
    -- only arrived in a backfill.
    INSERT INTO excursions (shipment_id, truck_id, excursion_type, started_at, ended_at,
                            peak_value, degree_minutes, detected_at, detection,
                            data_completeness_pct)
    WITH hits AS (
        SELECT s.shipment_id, s.truck_id, p.allowed_minutes_out AS allowed, k.kind,
               r.event_time, k.val, k.excess
        FROM shipments s
        JOIN product_profiles p USING (profile_id)
        JOIN readings r ON r.shipment_id = s.shipment_id
        CROSS JOIN LATERAL (
            SELECT max(c) AS hi, min(c) AS lo FROM unnest(r.cargo_temp_c) AS c
        ) AS probe
        CROSS JOIN LATERAL (VALUES
            ('heat',   probe.hi,    probe.hi - p.max_temp_c),
            ('freeze', probe.lo,    p.min_temp_c - probe.lo),
            ('light',  r.light_lux, r.light_lux - p.max_light_lux)
        ) AS k(kind, val, excess)
        WHERE k.excess > 0
    ), breaks AS (
        -- A new run starts when the previous out-of-range reading is > 1 min earlier
        SELECT h.*,
               CASE WHEN h.event_time - lag(h.event_time) OVER w <= interval '1 min'
                    THEN 0 ELSE 1 END AS new_run
        FROM hits h
        WINDOW w AS (PARTITION BY h.shipment_id, h.kind ORDER BY h.event_time)
    ), numbered AS (
        SELECT b.*, sum(b.new_run) OVER (PARTITION BY b.shipment_id, b.kind
                                         ORDER BY b.event_time) AS run_no
        FROM breaks b
    ), runs AS (
        SELECT shipment_id, truck_id, kind, max(allowed) AS allowed,
               min(event_time) AS started, max(event_time) AS ended,
               CASE kind WHEN 'freeze' THEN min(val) ELSE max(val) END AS peak,
               CASE WHEN kind IN ('heat', 'freeze') THEN sum(excess) * 10 / 60 END AS dm
        FROM numbered
        GROUP BY shipment_id, truck_id, kind, run_no
        HAVING count(*) * 10 >= max(allowed) * 60
    )
    SELECT x.shipment_id, x.truck_id, x.kind, x.started, x.ended, x.peak, x.dm,
           CASE WHEN w.any_buffered THEN w.last_received + interval '2 s'
                ELSE x.started + x.allowed * interval '1 min' + interval '5 s' END,
           CASE WHEN w.any_buffered THEN 'retroactive' ELSE 'live' END,
           c.pct
    FROM runs x
    CROSS JOIN LATERAL (
        SELECT bool_or(r.buffered) AS any_buffered, max(r.received_at) AS last_received
        FROM readings r
        WHERE r.shipment_id = x.shipment_id
          AND r.event_time BETWEEN x.started AND x.started + x.allowed * interval '1 min'
    ) AS w
    CROSS JOIN LATERAL (
        SELECT round(100.0 * count(*)
                     / (extract(epoch FROM max(r.event_time) - min(r.event_time)) / 10 + 1), 1) AS pct
        FROM readings r WHERE r.shipment_id = x.shipment_id
    ) AS c;

    -- Shock: every impact above the profile limit is its own excursion
    INSERT INTO excursions (shipment_id, truck_id, excursion_type, started_at, ended_at,
                            peak_value, degree_minutes, detected_at, detection,
                            data_completeness_pct)
    SELECT s.shipment_id, s.truck_id, 'shock', r.event_time, r.event_time, r.shock_g, NULL,
           r.received_at + interval '1 s', 'live', 100
    FROM shipments s
    JOIN product_profiles p USING (profile_id)
    JOIN readings r ON r.shipment_id = s.shipment_id
    WHERE r.shock_g > p.max_shock_g;

    UPDATE shipments s
    SET verdict_updated_at = greatest(s.arrived_at,
                                      (SELECT max(e.detected_at) FROM excursions e
                                       WHERE e.shipment_id = s.shipment_id))
    WHERE s.verdict <> 'Pending';

    -- ---------------------------------------------------------------- alerts
    INSERT INTO alerts (shipment_id, truck_id, excursion_id, alert_type, severity, retroactive,
                        message, raised_at, acknowledged_at, acknowledged_by)
    SELECT e.shipment_id, e.truck_id, e.id, 'excursion',
           CASE WHEN e.excursion_type IN ('heat', 'freeze') THEN 'critical' ELSE 'warning' END,
           e.detection = 'retroactive',
           format('%s excursion on %s: peak %s%s%s', initcap(e.excursion_type), e.shipment_id,
                  round(e.peak_value::numeric, 1),
                  CASE e.excursion_type WHEN 'light' THEN ' lux' WHEN 'shock' THEN ' g'
                                        ELSE ' C' END,
                  CASE WHEN e.detection = 'retroactive'
                       THEN ' (found after late data arrived)' ELSE '' END),
           e.detected_at,
           CASE WHEN s.review_outcome IS NOT NULL THEN e.detected_at + interval '20 min' END,
           CASE WHEN s.review_outcome IS NOT NULL THEN 'qc.demo' END
    FROM excursions e JOIN shipments s USING (shipment_id);

    INSERT INTO alerts (shipment_id, truck_id, alert_type, severity, retroactive, message, raised_at)
    SELECT sh.shipment_id, g.truck_id, 'coverage_gap', 'warning', false,
           format('%s: readings seq %s-%s %s', g.truck_id, g.seq_from, g.seq_to,
                  CASE g.state WHEN 'lost' THEN 'lost' ELSE 'missing, arriving late' END),
           g.detected_at
    FROM coverage_gaps g
    CROSS JOIN LATERAL (
        SELECT r.shipment_id FROM readings r
        WHERE r.truck_id = g.truck_id AND r.boot_id = g.boot_id LIMIT 1
    ) AS sh
    WHERE g.boot_id LIKE 'seed%';

    INSERT INTO alerts (shipment_id, truck_id, alert_type, severity, retroactive, message, raised_at)
    SELECT sh.shipment_id, c.truck_id, 'offline', 'info', false,
           format('%s offline (Last Will)', c.truck_id), c.started_at
    FROM connectivity_sessions c
    CROSS JOIN LATERAL (
        SELECT r.shipment_id FROM readings r
        WHERE r.truck_id = c.truck_id AND r.boot_id = c.boot_id LIMIT 1
    ) AS sh
    WHERE c.state = 'offline' AND c.boot_id LIKE 'seed%';

    -- --------------------------------------------------------------- reviews
    INSERT INTO reviews (shipment_id, outcome, reviewer, notes, created_at)
    SELECT s.shipment_id, s.review_outcome, 'qc.demo', v.notes, s.arrived_at + interval '20 hours'
    FROM shipments s
    JOIN (VALUES
        ('SHIP-0002', 'Cargo held above 29.4 C for over an hour while parked at a lunch stop. '
                      'Retailer reported flat, off-tasting cans. Raised with the carrier.'),
        ('SHIP-0003', 'Probe dipped about 2 C below freezing. QC sampled 6 bottles from the '
                      'pallet: no sediment or haze. Released.'),
        ('SHIP-0004', '40 minutes of readings lost during an outage. The rest of the trip was '
                      'in range, but the gap cannot be verified.'),
        ('SHIP-0007', 'Two impacts above 10 g (pothole, then dropped at unload). Keg valve '
                      'intact, but the brewer asked for a quality hold.')
    ) AS v(shipment_id, notes) USING (shipment_id);

    -- -------------------------------------------------------------- audit log
    INSERT INTO audit_log (at, actor, entity, entity_id, action, details)
    SELECT at, actor, entity, entity_id, action, details FROM (
        SELECT created_at AS at, 'seed' AS actor, 'shipment' AS entity, shipment_id AS entity_id,
               'created' AS action,
               jsonb_build_object('batch_id', batch_id, 'truck_id', truck_id) AS details
        FROM shipments
        UNION ALL
        SELECT departed_at, 'system', 'shipment', shipment_id, 'departed', NULL
        FROM shipments WHERE departed_at IS NOT NULL
        UNION ALL
        SELECT arrived_at, 'system', 'shipment', shipment_id, 'arrived', NULL
        FROM shipments WHERE arrived_at IS NOT NULL
        UNION ALL
        SELECT verdict_updated_at, 'processor', 'shipment', shipment_id, 'verdict',
               jsonb_build_object('verdict', verdict, 'flag_types', flag_types)
        FROM shipments WHERE verdict <> 'Pending'
        UNION ALL
        SELECT created_at, reviewer, 'review', shipment_id, 'recorded',
               jsonb_build_object('outcome', outcome)
        FROM reviews
        UNION ALL
        SELECT acknowledged_at, acknowledged_by, 'alert', id::text, 'acknowledged',
               jsonb_build_object('shipment_id', shipment_id)
        FROM alerts WHERE acknowledged_at IS NOT NULL
    ) AS entries
    ORDER BY at;

    -- -------------------------------------------------------------- ingest ops
    INSERT INTO ingest_stats (worker_id, window_start, window_end, received, stored,
                              duplicates, late, rejected)
    SELECT 'cargo-ingest-1', h, h + interval '1 hour',
           count(*) + CASE WHEN bool_or(buffered) THEN 3 ELSE 0 END,
           count(*),
           CASE WHEN bool_or(buffered) THEN 3 ELSE 0 END,   -- QoS 1 redeliveries at reconnect
           count(*) FILTER (WHERE buffered),
           0
    FROM (SELECT date_trunc('hour', received_at) AS h, buffered
          FROM readings WHERE boot_id LIKE 'seed%') AS r
    GROUP BY h;

    INSERT INTO rejected_messages (received_at, topic, payload, reason) VALUES
        ('2026-09-10T15:12:04Z', 'wvicba/v1/trucks/TRK-03/telemetry',
         '{"v": 1, "truck_id": "TRK-03", "boot_id": "4be1", "seq": 17',
         'invalid JSON: unexpected end of input'),
        ('2026-09-10T15:40:31Z', 'wvicba/v1/trucks/TRK-03/telemetry',
         '{"v": 1, "truck_id": "TRK-03", "seq": 18, "event_time": "2026-09-10T15:40:30Z"}',
         'schema: required property "boot_id" is missing'),
        ('2026-09-24T16:05:10Z', 'wvicba/v1/trucks/TRK-08/telemetry',
         '{"v": 1, "truck_id": "TRK-08", "boot_id": "seed0007", "seq": 999999, "cargo_temp_c": [150.0, 4.1]}',
         'schema: cargo_temp_c[0] 150.0 is greater than the maximum of 85'),
        ('2026-10-06T14:20:00Z', 'wvicba/v1/trucks/TRK-99/telemetry',
         '{"v": 1, "truck_id": "TRK-99", "boot_id": "a1b2", "seq": 1}',
         'unknown truck_id TRK-99'),
        ('2026-10-06T14:21:00Z', 'wvicba/v1/trucks/TRK-01/telemetry',
         '{"v": 2, "truck_id": "TRK-01", "boot_id": "c3d4", "seq": 5}',
         'unsupported payload version 2');

    RAISE NOTICE 'dev seed: applied';
END;
$$;

SELECT dev_seed.run();
DROP SCHEMA dev_seed CASCADE;
