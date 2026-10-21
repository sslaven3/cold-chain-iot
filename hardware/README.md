# Optional: real hardware "truck"

Stretch goal (architecture doc section 6). An ESP32 with real sensors publishes the **same
telemetry payload** (`contracts/telemetry.schema.json`) to the same broker, so it shows up
on the dashboard next to the simulated trucks. Nothing depends on it.

- Use QoS 1 (ESPHome, ESP-IDF `esp-mqtt` or `arduino-mqtt`). Avoid PubSubClient, which is
  QoS 0 only.
- Put Wi-Fi and MQTT credentials in `secrets.yaml` (gitignored).
- Needs a TLS listener on 8883 and that port opened in the IONOS firewall
  (runbook step 0).
- Earliest start: after the Nov 4 check-in, once ingest and the payload schema are stable.
