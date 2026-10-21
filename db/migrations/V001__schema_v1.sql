-- Schema v1. Architecture doc section 4.
-- SQL-first: this file is the source of truth for both Python and C#.
-- All timestamps are timestamptz in UTC. Temperatures are Celsius.

CREATE EXTENSION IF NOT EXISTS timescaledb;

-- ---------------------------------------------------------------- fleet
CREATE TABLE carriers (
    carrier_id      text PRIMARY KEY,
    name            text NOT NULL,
    carrier_type    text NOT NULL CHECK (carrier_type IN ('self-distributed', 'third-party')),
    created_at      timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE trucks (
    truck_id        text PRIMARY KEY,                -- also the MQTT username
    carrier_id      text NOT NULL REFERENCES carriers,
    label           text,
    refrigerated    boolean NOT NULL DEFAULT false,  -- most WVICBA carriers are not
    created_at      timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE devices (
    device_id       text PRIMARY KEY,
    truck_id        text NOT NULL REFERENCES trucks,
    kind            text NOT NULL DEFAULT 'simulated' CHECK (kind IN ('simulated', 'esp32', 'shelly')),
    firmware        text,
    created_at      timestamptz NOT NULL DEFAULT now()
);

-- ------------------------------------------------------------- products
CREATE TABLE product_profiles (
    profile_id              text PRIMARY KEY,
    name                    text NOT NULL,
    container_type          text NOT NULL CHECK (container_type IN ('can', 'bottle', 'keg')),
    min_temp_c              real NOT NULL,
    max_temp_c              real NOT NULL,
    allowed_minutes_out     integer NOT NULL CHECK (allowed_minutes_out >= 0),
    max_light_lux           real,                   -- null = light not monitored
    max_shock_g             real,                   -- null = shock not monitored
    CHECK (min_temp_c < max_temp_c)
);

-- ------------------------------------------------------------ shipments
CREATE TABLE shipments (
    shipment_id         text PRIMARY KEY,
    batch_id            text NOT NULL,
    beer_name           text NOT NULL,
    brewer              text NOT NULL,
    container_type      text NOT NULL CHECK (container_type IN ('can', 'bottle', 'keg')),
    packaging_material  text,
    profile_id          text NOT NULL REFERENCES product_profiles,
    carrier_id          text NOT NULL REFERENCES carriers,
    truck_id            text NOT NULL REFERENCES trucks,
    origin_name         text NOT NULL,
    origin_zip          text,
    origin_lat          double precision,
    origin_lon          double precision,
    destination_name    text NOT NULL,
    destination_zip     text,
    destination_lat     double precision,
    destination_lon     double precision,
    departed_at         timestamptz,
    arrived_at          timestamptz,
    -- SENG564 verdict terms. "Incomplete" is never collapsed into "Not Flagged".
    verdict             text NOT NULL DEFAULT 'Pending'
                        CHECK (verdict IN ('Pending', 'Not Flagged', 'Flagged',
                                           'Incomplete / Unable to Verify', 'Flagged + Incomplete')),
    flag_types          text[] NOT NULL DEFAULT '{}',   -- subset of heat, freeze, light, shock
    verdict_updated_at  timestamptz,
    review_outcome      text CHECK (review_outcome IN ('Concern Found', 'No Concern Found',
                                                       'Not Enough Information')),
    created_at          timestamptz NOT NULL DEFAULT now(),
    CHECK (flag_types <@ ARRAY['heat', 'freeze', 'light', 'shock']),
    CHECK (arrived_at IS NULL OR departed_at IS NULL OR arrived_at >= departed_at)
);
CREATE INDEX shipments_truck_departed_idx ON shipments (truck_id, departed_at);

-- -------------------------------------------------------------- readings
-- No foreign keys: ingest must never fail a batch because of reference data.
-- Unknown trucks are caught by validation and sent to rejected_messages.
CREATE TABLE readings (
    truck_id        text NOT NULL,
    boot_id         text NOT NULL,
    seq             bigint NOT NULL,
    event_time      timestamptz NOT NULL,
    sent_time       timestamptz NOT NULL,
    received_at     timestamptz NOT NULL DEFAULT now(),
    buffered        boolean NOT NULL,
    shipment_id     text,
    cargo_temp_c    real[] NOT NULL,
    ambient_temp_c  real,
    humidity_pct    real,
    light_lux       real,
    shock_g         real,
    door_open       boolean NOT NULL,
    lat             double precision,
    lon             double precision,
    speed_kph       real,
    heading         real,
    battery_pct     real,
    rssi_dbm        real,
    buffer_depth    integer,
    -- Idempotency key. QoS 1 redeliveries hit this and are counted, not stored.
    CONSTRAINT readings_identity UNIQUE (truck_id, boot_id, seq, event_time)
);
SELECT create_hypertable('readings', 'event_time', chunk_time_interval => INTERVAL '1 day');
CREATE INDEX readings_shipment_time_idx ON readings (shipment_id, event_time DESC);

CREATE TABLE device_events (
    truck_id        text NOT NULL,
    boot_id         text NOT NULL,
    seq             bigint NOT NULL,
    event_time      timestamptz NOT NULL,
    sent_time       timestamptz NOT NULL,
    received_at     timestamptz NOT NULL DEFAULT now(),
    buffered        boolean NOT NULL,
    shipment_id     text,
    event_type      text NOT NULL CHECK (event_type IN ('door_open', 'door_close', 'shock', 'boot',
                                                        'power_loss', 'power_restore')),
    value           real,
    detail          text,
    PRIMARY KEY (truck_id, boot_id, seq)
);
CREATE INDEX device_events_truck_time_idx ON device_events (truck_id, event_time);

-- ---------------------------------------------------------- connectivity
CREATE TABLE connectivity_sessions (
    id              bigserial PRIMARY KEY,
    truck_id        text NOT NULL,
    boot_id         text,
    state           text NOT NULL CHECK (state IN ('online', 'offline')),
    started_at      timestamptz NOT NULL,
    ended_at        timestamptz,
    source          text NOT NULL CHECK (source IN ('status', 'lwt', 'heartbeat'))
);
CREATE INDEX connectivity_sessions_truck_idx ON connectivity_sessions (truck_id, started_at);

-- Missing seq ranges per truck boot. open -> backfilled (data arrived late)
-- or open -> lost (gave up waiting). Never treated as safe.
CREATE TABLE coverage_gaps (
    id                  bigserial PRIMARY KEY,
    truck_id            text NOT NULL,
    boot_id             text NOT NULL,
    seq_from            bigint NOT NULL,
    seq_to              bigint NOT NULL,
    gap_start_time      timestamptz NOT NULL,   -- event_time of last reading before the gap
    gap_end_time        timestamptz,            -- event_time of first reading after the gap
    state               text NOT NULL DEFAULT 'open' CHECK (state IN ('open', 'backfilled', 'lost')),
    detected_at         timestamptz NOT NULL DEFAULT now(),
    resolved_at         timestamptz,
    CHECK (seq_from <= seq_to),
    UNIQUE (truck_id, boot_id, seq_from)
);

-- ------------------------------------------------------- evaluation output
CREATE TABLE excursions (
    id                      bigserial PRIMARY KEY,
    shipment_id             text REFERENCES shipments,
    truck_id                text NOT NULL,
    excursion_type          text NOT NULL CHECK (excursion_type IN ('heat', 'freeze', 'light', 'shock')),
    started_at              timestamptz NOT NULL,
    ended_at                timestamptz,             -- null while ongoing
    peak_value              real NOT NULL,
    degree_minutes          real,                    -- temperature excursions only
    detected_at             timestamptz NOT NULL DEFAULT now(),
    detection               text NOT NULL CHECK (detection IN ('live', 'retroactive')),
    data_completeness_pct   real NOT NULL CHECK (data_completeness_pct BETWEEN 0 AND 100)
);
CREATE INDEX excursions_shipment_idx ON excursions (shipment_id, started_at);

CREATE TABLE alerts (
    id              bigserial PRIMARY KEY,
    shipment_id     text REFERENCES shipments,
    truck_id        text NOT NULL,
    excursion_id    bigint REFERENCES excursions,
    alert_type      text NOT NULL CHECK (alert_type IN ('excursion', 'coverage_gap', 'offline', 'verdict_changed')),
    severity        text NOT NULL CHECK (severity IN ('info', 'warning', 'critical')),
    retroactive     boolean NOT NULL DEFAULT false,  -- found only after late data arrived
    message         text NOT NULL,
    raised_at       timestamptz NOT NULL DEFAULT now(),
    acknowledged_at timestamptz,
    acknowledged_by text
);
CREATE INDEX alerts_raised_idx ON alerts (raised_at DESC);

CREATE TABLE reviews (
    id              bigserial PRIMARY KEY,
    shipment_id     text NOT NULL REFERENCES shipments,
    outcome         text NOT NULL CHECK (outcome IN ('Concern Found', 'No Concern Found',
                                                     'Not Enough Information')),
    reviewer        text NOT NULL,
    notes           text,
    created_at      timestamptz NOT NULL DEFAULT now()
);

-- ------------------------------------------------------------ audit / ops
CREATE TABLE audit_log (
    id              bigserial PRIMARY KEY,
    at              timestamptz NOT NULL DEFAULT now(),
    actor           text NOT NULL,          -- 'system', 'processor', or a user name
    entity          text NOT NULL,          -- 'shipment', 'review', ...
    entity_id       text NOT NULL,
    action          text NOT NULL,
    details         jsonb
);
CREATE INDEX audit_log_entity_idx ON audit_log (entity, entity_id, at);

-- Append-only: sensor evidence and the audit trail can't be edited.
CREATE FUNCTION forbid_modification() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION '% is append-only (% rejected)', TG_TABLE_NAME, TG_OP;
END;
$$;

CREATE TRIGGER audit_log_append_only
    BEFORE UPDATE OR DELETE ON audit_log
    FOR EACH ROW EXECUTE FUNCTION forbid_modification();

CREATE TRIGGER readings_append_only
    BEFORE UPDATE ON readings
    FOR EACH ROW EXECUTE FUNCTION forbid_modification();

CREATE TRIGGER reviews_append_only
    BEFORE UPDATE OR DELETE ON reviews
    FOR EACH ROW EXECUTE FUNCTION forbid_modification();

CREATE TABLE ingest_stats (
    id              bigserial PRIMARY KEY,
    worker_id       text NOT NULL,
    window_start    timestamptz NOT NULL,
    window_end      timestamptz NOT NULL,
    received        integer NOT NULL DEFAULT 0,
    stored          integer NOT NULL DEFAULT 0,
    duplicates      integer NOT NULL DEFAULT 0,
    late            integer NOT NULL DEFAULT 0,  -- buffered or received well after event_time
    rejected        integer NOT NULL DEFAULT 0
);

CREATE TABLE rejected_messages (
    id              bigserial PRIMARY KEY,
    received_at     timestamptz NOT NULL DEFAULT now(),
    topic           text NOT NULL,
    payload         text NOT NULL,
    reason          text NOT NULL
);
