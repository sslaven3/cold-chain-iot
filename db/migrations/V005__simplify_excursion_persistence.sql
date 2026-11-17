-- Remove superseded-record tracking in favor of
-- direct excursion reconciliation.

DROP INDEX IF EXISTS excursions_processor_current_idx;

ALTER TABLE excursions
DROP COLUMN is_current;

-- Support processor-generated excursion lookups.
CREATE INDEX excursions_processor_idx
ON excursions (shipment_id, excursion_type, started_at)
WHERE source = 'processor';