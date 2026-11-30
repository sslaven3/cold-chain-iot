-- One definition of a seeded shipment (cleanup from the PR #10 review).
--
-- The processor must leave the dev seed's hand-made shipments alone (fixed verdicts,
-- excursions, alerts, reviews). That used to be decided in eleven places three different
-- ways: a hard-coded list of ids in C# (SHIP-0001 to SHIP-0010), "has readings from a seed
-- boot", and "has an excursion with source 'seed'". Now it's one column. db/seed/dev_seed.sql
-- sets it for the shipments it creates; this marks the ones already seeded, using all
-- three old tests so nothing that was protected stops being protected.

ALTER TABLE shipments ADD COLUMN seeded boolean NOT NULL DEFAULT false;

UPDATE shipments s
SET seeded = true
WHERE s.shipment_id IN ('SHIP-0001', 'SHIP-0002', 'SHIP-0003', 'SHIP-0004', 'SHIP-0005',
                        'SHIP-0006', 'SHIP-0007', 'SHIP-0008', 'SHIP-0009', 'SHIP-0010')
   OR EXISTS (SELECT 1 FROM readings r
              WHERE r.shipment_id = s.shipment_id AND r.boot_id LIKE 'seed%')
   OR EXISTS (SELECT 1 FROM excursions e
              WHERE e.shipment_id = s.shipment_id AND e.source = 'seed');
