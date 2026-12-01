# Optional: real hardware "truck"

Stretch goal (architecture doc §11), mainly for learning. An ESP32 with real sensors publishes the **same
telemetry payload** (`contracts/telemetry.schema.json`) to the same broker, so it shows up
on the dashboard next to the simulated trucks. Nothing depends on it.

| Part | Stands in for | Approx. cost* |
|---|---|---|
| ESP32 dev board (often 2–3 packs) | Truck gateway (Wi-Fi + MQTT) | $6–10 each |
| DS18B20 waterproof probe | Cargo temperature probe | $2–4 each |
| SHT31 or BME280 breakout | Ambient temperature + humidity | $5–10 |
| BH1750 | Light (bottle light-strike) | $2–4 |
| MPU6050 | Shock / handling | $3–5 |
| Reed switch + magnet | Door open/close | $1–2 |
| NEO-6M GPS module | GPS (needs sky view) | $8–15 |
| Breadboard + jumper wires | Wiring | ~$10 |

\*Typical Amazon/AliExpress ranges; check current listings. A starter kit (ESP32 + DS18B20 + SHT31) is about $20; the full kit is about $40–60 per person.

- **No-code alternative:** Shelly H&T Gen3 ($40.99 at us.shelly.com, Oct 2026). Battery-powered temperature/humidity sensor with native MQTT. Temperature and humidity only.
- Use QoS 1 (ESPHome, ESP-IDF `esp-mqtt` or `arduino-mqtt`). Avoid PubSubClient, which is
  QoS 0 only.
- Put Wi-Fi and MQTT credentials in `secrets.yaml` (gitignored).
- Mosquitto's TLS listener on 8883 already exists, but it takes only client certificates
  (raising `NUM_TRUCKS` and rerunning `scripts/make-mqtt-certs.sh` issues one for a new
  truck id), and the port would have to be opened in the IONOS firewall (runbook step 0).
- Earliest start: once ingest and the payload schema are stable (after Sprint 2).

Useful experiments:

1. **Calibrate the thermal model:** put the DS18B20 in a cooler or case of cans, in a parked car on a sunny day or in a freezer. Fit the simulator's cargo time constant (tau) and solar gain to the real heating and cooling curves.
2. **Real store-and-forward:** drop the Wi-Fi hotspot, buffer readings to flash (LittleFS), reconnect, and watch the backlog replay through the same ingest and dedup path.
