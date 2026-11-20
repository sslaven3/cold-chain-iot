#!/usr/bin/env sh
# Makes the X.509 certificates for MQTT over TLS (listener 8883):
#   - a private CA for this deployment
#   - a server certificate for Mosquitto
#   - one client certificate per truck, CN = TRK-01 .. TRK-<NUM_TRUCKS>
#   - one client certificate for cargo-ingest
#
# The broker uses each client certificate's CN as the MQTT username
# (use_identity_as_username), so infra/mosquitto/acl applies unchanged. Event
# Grid MQTT works the same way (CN = client authentication name), which is
# what scripts/eventgrid-spike/make-certs.sh tested on Nov 15.
#
# Output (gitignored), one folder per consumer so each container only sees
# its own keys:
#   infra/mosquitto/certs/ca/       ca.crt, ca.key       never mounted
#   infra/mosquitto/certs/broker/   ca.crt, server.crt/key   -> mosquitto
#   infra/mosquitto/certs/trucks/   ca.crt, TRK-NN.crt/key   -> truck-sim
#   infra/mosquitto/certs/ingest/   ca.crt, cargo-ingest.crt/key -> cargo-ingest
#
# Safe to re-run: existing files are kept, so raising NUM_TRUCKS only adds
# the new trucks. To start over (new CA): rm -rf infra/mosquitto/certs
# Then: docker compose up -d   (or restart mosquitto cargo-ingest truck-sim)
#
# Extra DNS names for the server certificate (e.g. the VPS name, if trucks
# outside Docker will connect): MQTT_SERVER_NAMES="mqtt.example.org other.name"
set -eu

cd "$(dirname "$0")/.."
if [ -f .env ]; then
  # shellcheck disable=SC1091
  set -a; . ./.env; set +a
fi

NUM_TRUCKS="${NUM_TRUCKS:-12}"
INGEST_ID="${MQTT_INGEST_USER:-cargo-ingest}"
DAYS="${MQTT_CERT_DAYS:-365}"
ROOT=infra/mosquitto/certs

# Git Bash on Windows rewrites arguments that start with "/" (like -subj).
export MSYS_NO_PATHCONV=1
umask 077
mkdir -p "$ROOT/ca" "$ROOT/broker" "$ROOT/trucks" "$ROOT/ingest"

CA_KEY="$ROOT/ca/ca.key"
CA_CRT="$ROOT/ca/ca.crt"
if [ ! -f "$CA_KEY" ]; then
  openssl req -x509 -new -nodes -newkey rsa:2048 -sha256 -days "$((DAYS * 3))" \
    -keyout "$CA_KEY" -out "$CA_CRT" -subj "/CN=coldchain-mqtt-ca" \
    -addext "basicConstraints=critical,CA:TRUE" \
    -addext "keyUsage=critical,keyCertSign,cRLSign" 2>/dev/null
  echo "Made a new CA: $CA_CRT"
fi

# sign <dir> <name> <CN> <extfile-contents>
sign() {
  dir=$1 name=$2 cn=$3 ext=$4
  [ -f "$dir/$name.crt" ] && return 0
  openssl req -new -nodes -newkey rsa:2048 -sha256 \
    -keyout "$dir/$name.key" -out "$dir/$name.csr" -subj "/CN=$cn" 2>/dev/null
  printf '%b' "$ext" > "$dir/$name.ext"
  openssl x509 -req -in "$dir/$name.csr" -CA "$CA_CRT" -CAkey "$CA_KEY" \
    -CAcreateserial -CAserial "$ROOT/ca/ca.srl" -days "$DAYS" -sha256 \
    -extfile "$dir/$name.ext" -out "$dir/$name.crt" 2>/dev/null
  rm -f "$dir/$name.csr" "$dir/$name.ext"
  echo "  $dir/$name.crt  (CN=$cn)"
}

CLIENT_EXT='basicConstraints=CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\nextendedKeyUsage=clientAuth\n'

# Server: "mosquitto" for containers on the compose networks, localhost for
# tools and tests on the host.
SAN="DNS:mosquitto,DNS:localhost,IP:127.0.0.1"
for n in ${MQTT_SERVER_NAMES:-}; do SAN="$SAN,DNS:$n"; done
sign "$ROOT/broker" server mosquitto \
  "basicConstraints=CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\nextendedKeyUsage=serverAuth\nsubjectAltName=$SAN\n"

i=1
while [ "$i" -le "$NUM_TRUCKS" ]; do
  tid=$(printf 'TRK-%02d' "$i")
  sign "$ROOT/trucks" "$tid" "$tid" "$CLIENT_EXT"
  i=$((i + 1))
done

sign "$ROOT/ingest" "$INGEST_ID" "$INGEST_ID" "$CLIENT_EXT"

for d in broker trucks ingest; do cp "$CA_CRT" "$ROOT/$d/ca.crt"; done

# The containers run as their own users (mosquitto uid 1883, truck-sim's
# "sim", .NET's "app"), so the mounted keys must be readable by them. The CA
# key is never mounted and stays 0600. The certs/ folder itself is 0700, so
# other users on the host can't reach any of it (/opt/cold-chain is 2775,
# runbook step 7); Docker mounts each subfolder as root, so containers still can.
chmod 0755 "$ROOT/broker" "$ROOT/trucks" "$ROOT/ingest"
chmod 0644 "$ROOT"/broker/* "$ROOT"/trucks/* "$ROOT"/ingest/*
chmod 0700 "$ROOT/ca" "$ROOT"

echo "Certificates in $ROOT: 1 server, $NUM_TRUCKS trucks, 1 ingest (valid $DAYS days)."
