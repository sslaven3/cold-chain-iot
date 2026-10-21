-- Reference data the simulator and demo depend on.
-- Thresholds carry over from SENG564: heat > 85 F (29.4 C), freeze < 32 F (0 C).

INSERT INTO product_profiles
    (profile_id, name, container_type, min_temp_c, max_temp_c, allowed_minutes_out, max_light_lux, max_shock_g)
VALUES
    ('can-std',    'Aluminum can (standard)', 'can',    0.0, 29.4, 30, NULL,  8.0),
    ('bottle-std', 'Glass bottle (standard)', 'bottle', 0.0, 29.4, 30, 50.0,  4.0),
    ('keg-std',    'Keg (standard)',          'keg',    0.0, 29.4, 20, NULL, 10.0);

INSERT INTO carriers (carrier_id, name, carrier_type) VALUES
    ('ridge-freight',  'Ridge Freight Co.',       'third-party'),
    ('mountain-haul',  'Mountain State Haulers',  'third-party'),
    ('blackwater-own', 'Blackwater Brewing Co.',  'self-distributed');

-- Simulated fleet TRK-01 .. TRK-15, spread across the carriers.
INSERT INTO trucks (truck_id, carrier_id, label)
SELECT format('TRK-%s', lpad(n::text, 2, '0')),
       (ARRAY['ridge-freight', 'mountain-haul', 'blackwater-own'])[1 + (n - 1) % 3],
       format('Simulated truck %s', n)
FROM generate_series(1, 15) AS n;

INSERT INTO devices (device_id, truck_id, kind)
SELECT format('SIM-%s', substr(truck_id, 5)), truck_id, 'simulated' FROM trucks;
