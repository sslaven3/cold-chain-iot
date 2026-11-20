# Simulator tests

`pytest` runs the unit tests only (no network). The broker test is opt-in:

```bash
# from the repo root: start just the broker
# (needs .env, scripts/make-mqtt-passwd.sh, and scripts/make-mqtt-certs.sh)
docker compose up -d mosquitto
docker compose stop truck-sim          # the test uses TRK-01..03 too

# load MQTT_TRUCK_PASSWORD / MQTT_INGEST_PASSWORD from .env, then run it
set -a; . ./.env; set +a
cd sim && pytest -m integration
```

The broker is published on `127.0.0.1:1883` (passwords) and `127.0.0.1:8883` (client
certificates) only, so this works on a laptop or on the VPS itself. `test_e2e_certs.py`
reads the truck certificates from `infra/mosquitto/certs/trucks` (override with
`MQTT_TLS_DIR`). It checks that trucks connect by certificate, that one truck's
certificate can't publish as another truck, and that 8883 refuses a client with no
certificate.
