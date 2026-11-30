-- Live updates (stretch goal, docs/architecture-and-plan.md section 11). Triggers send a
-- Postgres NOTIFY whenever something the dashboard shows changes, whoever wrote it
-- (ingest, the processor, the API, or the seed). Cargo.Api's LiveRelay LISTENs on these
-- channels and pushes the events to browsers through SignalR (/hubs/live).
--
-- Payloads are small JSON objects. Postgres delivers an identical NOTIFY (same channel and
-- payload) once per transaction, so a batch of readings from one truck sends one message.
--
--   live_readings  {"truckId": ...}                                  readings stored
--   live_alerts    {"alertId", "shipmentId", "truckId", "action"}   raised or acknowledged
--   live_shipments {"shipmentId": ...}                               created, or its verdict,
--                                                                    flags, trip times, or
--                                                                    review changed

CREATE FUNCTION notify_live_reading() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    PERFORM pg_notify('live_readings', json_build_object('truckId', NEW.truck_id)::text);
    RETURN NULL;
END;
$$;

-- Row-level: TimescaleDB hypertables don't support statement triggers with transition
-- tables. The per-truck payload keeps it to one NOTIFY per truck per ingest batch.
CREATE TRIGGER readings_live_notify
    AFTER INSERT ON readings
    FOR EACH ROW EXECUTE FUNCTION notify_live_reading();

CREATE FUNCTION notify_live_alert() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' OR NEW.acknowledged_at IS DISTINCT FROM OLD.acknowledged_at THEN
        PERFORM pg_notify('live_alerts', json_build_object(
            'alertId', NEW.id,
            'shipmentId', NEW.shipment_id,
            'truckId', NEW.truck_id,
            'action', CASE WHEN TG_OP = 'INSERT' THEN 'raised' ELSE 'acknowledged' END)::text);
    END IF;
    RETURN NULL;
END;
$$;

CREATE TRIGGER alerts_live_notify
    AFTER INSERT OR UPDATE ON alerts
    FOR EACH ROW EXECUTE FUNCTION notify_live_alert();

CREATE FUNCTION notify_live_shipment() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT'
       OR NEW.verdict IS DISTINCT FROM OLD.verdict
       OR NEW.flag_types IS DISTINCT FROM OLD.flag_types
       OR NEW.departed_at IS DISTINCT FROM OLD.departed_at
       OR NEW.arrived_at IS DISTINCT FROM OLD.arrived_at
       OR NEW.review_outcome IS DISTINCT FROM OLD.review_outcome THEN
        PERFORM pg_notify('live_shipments',
                          json_build_object('shipmentId', NEW.shipment_id)::text);
    END IF;
    RETURN NULL;
END;
$$;

CREATE TRIGGER shipments_live_notify
    AFTER INSERT OR UPDATE ON shipments
    FOR EACH ROW EXECUTE FUNCTION notify_live_shipment();
