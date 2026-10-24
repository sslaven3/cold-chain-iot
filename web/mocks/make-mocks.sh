#!/usr/bin/env sh
# Regenerates web/src/mocks/*.json from the dev seed (db/seed/dev_seed.sql).
# Starts a throwaway TimescaleDB container, applies the migrations and the seed,
# runs export.sql, writes the JSON files and removes the container. Needs Docker only.
#   sh web/mocks/make-mocks.sh
# Re-run after changing the seed, the migrations or export.sql. SHIP-0008 ("in transit")
# is relative to when this runs.
set -eu

cd "$(dirname "$0")/../.."
OUT=web/src/mocks
NAME=coldchain-mocks-$$
HOST_DIR=$(pwd -W 2>/dev/null || pwd)

cleanup() { docker rm -f "$NAME" >/dev/null 2>&1 || true; }
trap cleanup EXIT

MSYS_NO_PATHCONV=1 docker run -d --name "$NAME" -e POSTGRES_PASSWORD=mocks \
  -v "$HOST_DIR/db:/db:ro,z" -v "$HOST_DIR/web/mocks:/mocks:ro,z" \
  timescale/timescaledb:2.17.2-pg16 >/dev/null

# The image restarts Postgres once after init; wait until a real query works twice.
i=0
until docker exec "$NAME" psql -U postgres -tAc 'SELECT 1' >/dev/null 2>&1 \
   && sleep 2 && docker exec "$NAME" psql -U postgres -tAc 'SELECT 1' >/dev/null 2>&1; do
  i=$((i + 1)); [ "$i" -lt 60 ] || { echo "database did not start" >&2; exit 1; }
  sleep 1
done

psql_file() { MSYS_NO_PATHCONV=1 docker exec "$NAME" psql -X -q -v ON_ERROR_STOP=1 -U postgres --single-transaction -f "$1" >/dev/null; }
json() { docker exec "$NAME" psql -X -At -v ON_ERROR_STOP=1 -U postgres -c "SELECT jsonb_pretty($1)"; }

for f in $(cd db/migrations && ls *.sql); do psql_file "/db/migrations/$f"; done
psql_file /db/seed/dev_seed.sql 2>/dev/null
psql_file /mocks/export.sql

mkdir -p "$OUT"
json "mock.trucks()" > "$OUT/trucks.json"
json "mock.shipments()" > "$OUT/shipments.json"
json "mock.alerts()" > "$OUT/alerts.json"
for id in $(docker exec "$NAME" psql -X -At -U postgres -c "SELECT shipment_id FROM shipments ORDER BY 1"); do
  json "mock.shipment('$id')" > "$OUT/shipment-$id.json"
  json "mock.timeline('$id')" > "$OUT/timeline-$id.json"
done
json "mock.readings('SHIP-0005', (SELECT gap_end_time - interval '10 min' FROM coverage_gaps WHERE boot_id = 'seed0005'), (SELECT gap_end_time + interval '10 min' FROM coverage_gaps WHERE boot_id = 'seed0005'))" \
  > "$OUT/readings-SHIP-0005.json"

echo "Wrote $(ls "$OUT" | wc -l | tr -d ' ') files to $OUT"
