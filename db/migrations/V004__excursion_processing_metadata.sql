
-- Distinguish seeded excursions from generated ones.
ALTER TABLE excursions
ADD COLUMN source TEXT NOT NULL DEFAULT 'seed';

ALTER TABLE excursions
ADD CONSTRAINT excursions_source_check
CHECK (source IN ('seed', 'processor'));

-- Preserve historical records without exposing
-- superseded processor results as current.
ALTER TABLE excursions
ADD COLUMN is_current BOOLEAN NOT NULL DEFAULT TRUE;

-- Last confirmed violating reading.
-- This is not necessarily a recovery timestamp.
ALTER TABLE excursions
ADD COLUMN last_observed_at TIMESTAMPTZ;

-- Existing closed excursions have an observed endpoint.
UPDATE excursions
SET last_observed_at = ended_at
WHERE ended_at IS NOT NULL;

-- Support current generated excursion lookups.
CREATE INDEX excursions_processor_current_idx
ON excursions (shipment_id, excursion_type, started_at)
WHERE source = 'processor' AND is_current = TRUE;
