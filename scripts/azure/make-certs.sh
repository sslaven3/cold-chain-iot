#!/usr/bin/env sh
# Makes the Azure deployment's own CA and client certificates (CN = identity), so the
# VPS's CA key never leaves the VPS. Event Grid checks each client certificate against
# this CA and takes the CN as the client's authentication name.
#
# Output (gitignored): scripts/azure/out/certs/ca.crt, ca.key, <identity>.crt/.key for
# TRK-01..TRK-<NUM_TRUCKS>, cargo-ingest, and truck-watch. Safe to re-run: existing
# files are kept. To start over: rm -rf scripts/azure/out/certs
set -eu
. "$(dirname "$0")/lib.sh"

mkdir -p "$CERTS"
cd "$CERTS"
DAYS=${MQTT_CERT_DAYS:-120}

if [ ! -f ca.key ]; then
  openssl req -x509 -new -nodes -newkey rsa:2048 -sha256 -days "$DAYS" \
    -keyout ca.key -out ca.crt -subj "/CN=coldchain-azure-ca" \
    -addext "basicConstraints=critical,CA:TRUE" \
    -addext "keyUsage=critical,keyCertSign,cRLSign" 2>/dev/null
  echo "Made the CA (ca.crt, ca.key)."
fi

printf 'basicConstraints=CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\nextendedKeyUsage=clientAuth\n' > client.ext
made=0
for id in $(trucks) cargo-ingest truck-watch; do
  [ -f "$id.crt" ] && continue
  openssl req -new -nodes -newkey rsa:2048 -sha256 \
    -keyout "$id.key" -out "$id.csr" -subj "/CN=$id" 2>/dev/null
  openssl x509 -req -in "$id.csr" -CA ca.crt -CAkey ca.key -CAcreateserial \
    -days "$DAYS" -sha256 -extfile client.ext -out "$id.crt" 2>/dev/null
  rm -f "$id.csr"
  made=$((made + 1))
done
echo "Client certificates: $made new, in $CERTS"
