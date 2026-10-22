#!/bin/sh
# Applies db/migrations/*.sql in filename order, once each, inside one
# transaction per file. Run by the one-shot `migrate` compose service.
# Never edit a migration that has been applied on the VPS; add a new one.
set -eu

export PGPASSWORD="$POSTGRES_PASSWORD"
PSQL="psql -X -q -v ON_ERROR_STOP=1 -h ${PGHOST:-timescaledb} -U $POSTGRES_USER -d $POSTGRES_DB"

$PSQL -c "CREATE TABLE IF NOT EXISTS schema_migrations (
            version    text PRIMARY KEY,
            applied_at timestamptz NOT NULL DEFAULT now());"

for f in /db/migrations/*.sql; do
  v=$(basename "$f" .sql)
  if [ "$($PSQL -tAc "SELECT 1 FROM schema_migrations WHERE version = '$v'")" = "1" ]; then
    echo "migrate: $v already applied"
    continue
  fi
  echo "migrate: applying $v"
  $PSQL --single-transaction -f "$f" \
        -c "INSERT INTO schema_migrations (version) VALUES ('$v');"
done

echo "migrate: done"

# Development seed data (db/seed/*.sql). Each file guards itself, so re-running is a no-op.
if [ "${SEED_DEV_DATA:-false}" = "true" ]; then
  for f in /db/seed/*.sql; do
    echo "seed: applying $(basename "$f")"
    $PSQL --single-transaction -f "$f"
  done
fi
