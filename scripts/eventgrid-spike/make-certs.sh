#!/usr/bin/env sh
# Creates a throwaway CA and one client certificate per test identity.
# Each client cert's subject is CN=<identity>, which is also its Event Grid
# authentication name and its MQTT username.
#
# Output (gitignored): scripts/eventgrid-spike/out/certs/
set -eu

HERE=$(cd "$(dirname "$0")" && pwd)
OUT="$HERE/out/certs"
mkdir -p "$OUT"
cd "$OUT"

# Git Bash on Windows rewrites arguments that start with "/" (like -subj).
export MSYS_NO_PATHCONV=1

IDENTITIES="TRK-01 TRK-02 cargo-ingest truck-watch"

if [ ! -f ca.key ]; then
  openssl req -x509 -new -nodes -newkey rsa:2048 -sha256 -days 30 \
    -keyout ca.key -out ca.crt -subj "/CN=coldchain-spike-ca" \
    -addext "basicConstraints=critical,CA:TRUE" \
    -addext "keyUsage=critical,keyCertSign,cRLSign"
fi

for id in $IDENTITIES; do
  [ -f "$id.crt" ] && continue
  openssl req -new -nodes -newkey rsa:2048 -sha256 \
    -keyout "$id.key" -out "$id.csr" -subj "/CN=$id"
  printf 'basicConstraints=CA:FALSE\nkeyUsage=critical,digitalSignature,keyEncipherment\nextendedKeyUsage=clientAuth\n' > "$id.ext"
  openssl x509 -req -in "$id.csr" -CA ca.crt -CAkey ca.key -CAcreateserial \
    -days 30 -sha256 -extfile "$id.ext" -out "$id.crt"
  rm -f "$id.csr" "$id.ext"
done

echo "Certificates in $OUT:"
ls "$OUT"
