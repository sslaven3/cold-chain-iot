-- Alerts raised by the processor (stretch goal, docs/architecture-and-plan.md section 11).
--
-- The processor raises:
--   * an 'excursion' alert when it stores a new excursion: critical for heat and freeze,
--     warning otherwise, and retroactive when it was found only in buffered readings;
--   * a 'verdict_changed' alert when a shipment's verdict or flag types change
--     (ShipmentRepository.UpdateVerdictAsync).
-- 'offline' and 'coverage_gap' alerts still come only from the dev seed.

-- One alert per excursion. The seed already writes exactly one.
CREATE UNIQUE INDEX alerts_one_per_excursion
    ON alerts (excursion_id) WHERE excursion_id IS NOT NULL;

CREATE INDEX alerts_shipment_idx ON alerts (shipment_id, raised_at DESC);

-- The alert text for an excursion, in the seed's format plus °F for the dashboard:
-- "Heat excursion on SHIP-0005: peak 31.2 °C (88.2 °F) (found after late data arrived)"
CREATE FUNCTION excursion_alert_message(e excursions) RETURNS text
LANGUAGE sql STABLE AS $$
    SELECT format('%s excursion on %s: peak %s%s',
                  initcap(e.excursion_type), e.shipment_id,
                  CASE e.excursion_type
                      WHEN 'light' THEN round(e.peak_value::numeric, 1) || ' lux'
                      WHEN 'shock' THEN round(e.peak_value::numeric, 1) || ' g'
                      ELSE round(e.peak_value::numeric, 1) || ' °C ('
                           || round((e.peak_value * 9 / 5 + 32)::numeric, 1) || ' °F)'
                  END,
                  CASE WHEN e.detection = 'retroactive'
                       THEN ' (found after late data arrived)' ELSE '' END)
$$;

-- Existing seed alerts (on databases seeded before V007) get the same wording, so the
-- dashboard shows one format. db/seed/dev_seed.sql uses this function for new ones.
UPDATE alerts a
SET message = excursion_alert_message(e)
FROM excursions e
WHERE a.excursion_id = e.id
  AND a.alert_type = 'excursion';

-- Raises the alert for one excursion, once. Returns the alert id, or NULL when the
-- excursion already has one.
CREATE FUNCTION raise_excursion_alert(p_excursion_id bigint) RETURNS bigint
LANGUAGE sql AS $$
    INSERT INTO alerts (shipment_id, truck_id, excursion_id, alert_type, severity,
                        retroactive, message, raised_at)
    SELECT e.shipment_id, e.truck_id, e.id, 'excursion',
           CASE WHEN e.excursion_type IN ('heat', 'freeze') THEN 'critical' ELSE 'warning' END,
           e.detection = 'retroactive',
           excursion_alert_message(e),
           e.detected_at
    FROM excursions e
    WHERE e.id = p_excursion_id
    ON CONFLICT (excursion_id) WHERE excursion_id IS NOT NULL DO NOTHING
    RETURNING id
$$;

-- Backfill: excursions the processor stored before alerts existed (evaluation runs).
-- They're history, so they're raised already acknowledged, with an audit entry each,
-- instead of flooding the unacknowledged feed.
-- (Two statements: an UPDATE can't see rows inserted earlier in the same statement.)
SELECT count(raise_excursion_alert(e.id)) AS backfilled_alerts
FROM excursions e
WHERE e.source = 'processor';

WITH acked AS (
    UPDATE alerts a
    SET acknowledged_at = now(), acknowledged_by = 'V007 backfill'
    FROM excursions e
    WHERE a.excursion_id = e.id
      AND e.source = 'processor'
      AND a.acknowledged_at IS NULL
    RETURNING a.id, a.shipment_id, a.acknowledged_at
)
INSERT INTO audit_log (at, actor, entity, entity_id, action, details)
SELECT acknowledged_at, 'V007 backfill', 'alert', id::text, 'acknowledged',
       jsonb_build_object('shipment_id', shipment_id)
FROM acked;
