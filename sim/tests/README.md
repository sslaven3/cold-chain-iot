# Simulator tests

`pytest` runs the unit tests only (no network). The broker test is opt-in:

```bash
# from the repo root: start just the broker (needs .env + scripts/make-mqtt-passwd.sh)
docker compose up -d mosquitto
docker compose stop truck-sim          # the test uses TRK-01..03 too

# load MQTT_TRUCK_PASSWORD / MQTT_INGEST_PASSWORD from .env, then run it
set -a; . ./.env; set +a
cd sim && pytest -m integration
```

The broker is published on `127.0.0.1:1883` only, so this works on a laptop or on the
VPS itself.
