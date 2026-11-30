-- Coverage-gap tracking by the processor (stretch goal, docs/architecture-and-plan.md
-- section 11). Each cycle it looks for missing sequence numbers in the truck boots that
-- received data recently. Readings and device events share one seq counter per boot,
-- so a hole is a seq in neither table. See CoverageGapRepository for the rules
-- (open -> backfilled or lost, alerts, and the grace and recency windows).

-- Finding the boots that received data since the last cycle. The processor's existing
-- "which shipments got new readings" query filters on received_at too.
CREATE INDEX readings_received_idx ON readings (received_at);
CREATE INDEX device_events_received_idx ON device_events (received_at);

-- A shipment's gaps: its truck's gaps that start inside its window.
CREATE INDEX coverage_gaps_truck_time_idx ON coverage_gaps (truck_id, gap_start_time);

-- Open gaps are re-checked every cycle.
CREATE INDEX coverage_gaps_open_idx ON coverage_gaps (state) WHERE state = 'open';
