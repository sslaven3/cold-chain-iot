-- Shipments created through the API (POST /api/shipments, /depart, /arrive).
--
-- The processor finds shipments to re-evaluate by the readings that arrived since its
-- last cycle. A shipment that departs or arrives without new readings would never be
-- re-evaluated, so a clean shipment would stay Pending after it arrives. depart and
-- arrive set lifecycle_changed_at, and the processor also re-evaluates shipments whose
-- lifecycle_changed_at falls in its window.

ALTER TABLE shipments ADD COLUMN lifecycle_changed_at timestamptz;

CREATE INDEX shipments_lifecycle_changed_idx ON shipments (lifecycle_changed_at)
    WHERE lifecycle_changed_at IS NOT NULL;
