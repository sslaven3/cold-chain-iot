#!/usr/bin/env sh
# Generates infra/mosquitto/passwd (gitignored) from .env:
#   - the cargo-ingest user
#   - one user per truck, TRK-01 .. TRK-<NUM_TRUCKS>
# Re-run after changing passwords or NUM_TRUCKS, then:
#   docker compose restart mosquitto
set -eu

cd "$(dirname "$0")/.."
[ -f .env ] || { echo "No .env found. Copy .env.example to .env first." >&2; exit 1; }

# shellcheck disable=SC1091
set -a; . ./.env; set +a

NUM_TRUCKS="${NUM_TRUCKS:-12}"
OUT=infra/mosquitto/passwd
# rm, not truncate: a previous run left the file owned by the mosquitto uid
rm -f "$OUT"

# Build the plaintext list, then hash it in place with mosquitto_passwd -U
echo "${MQTT_INGEST_USER}:${MQTT_INGEST_PASSWORD}" >> "$OUT"
i=1
while [ "$i" -le "$NUM_TRUCKS" ]; do
  printf 'TRK-%02d:%s\n' "$i" "$MQTT_TRUCK_PASSWORD" >> "$OUT"
  i=$((i + 1))
done

# pwd -W + MSYS_NO_PATHCONV keep the bind mount working from Git Bash on Windows too
HOST_DIR=$(pwd -W 2>/dev/null || pwd)
MSYS_NO_PATHCONV=1 docker run --rm -v "$HOST_DIR/infra/mosquitto:/work:z" eclipse-mosquitto:2.0.20 \
  sh -c 'mosquitto_passwd -U /work/passwd && chown 1883:1883 /work/passwd && chmod 0700 /work/passwd'

echo "Wrote $OUT with $((NUM_TRUCKS + 1)) users."
