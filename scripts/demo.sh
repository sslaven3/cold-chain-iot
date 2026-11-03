#!/usr/bin/env bash
# Live split-screen demo of the pipeline for check-ins. Run it on the VPS from the
# project folder (needs tmux: sudo dnf install -y tmux):
#   bash scripts/demo.sh
# Four panes update live while the narrator pane (bottom right) walks through six
# steps; press Enter to advance. The last step closes the session.
#   ┌──────────────────────────┬──────────────────────────┐
#   │ truck-watch (broker side)│ cargo-ingest log         │
#   ├──────────────────────────┼──────────────────────────┤
#   │ database                 │ narrator                 │
#   └──────────────────────────┴──────────────────────────┘
# Ctrl+B then D detaches and leaves it running; bash scripts/demo.sh reattaches.
# Ctrl+B then Q, then a pane number, says which pane is which.
# DEMO_INGEST_RAW=1 shows the ingest log unfiltered.
set -euo pipefail

cd "$(dirname "$0")/.."
SESSION=cold-chain-demo
SELF="$PWD/scripts/demo.sh"
WATCH_CTR=cold-chain-demo-watch
TZ_SHOW=America/New_York

[ -f .env ] || { echo ".env not found: run this from the project folder on the VPS" >&2; exit 1; }
set -a; . ./.env; set +a

psql_q() {
  docker compose exec -T timescaledb \
    psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -X -q -P footer=off "$@"
}

# ----------------------------------------------------------------- panes

# truck-watch from the simulator's own image, on cloud_net so cutting
# field_net doesn't cut the watcher too. Each report replaces the last.
pane_watch() {
  local ctr image
  ctr=$(docker compose ps -q truck-sim)
  [ -n "$ctr" ] || { echo "truck-sim is not running"; return 1; }
  image=$(docker inspect -f '{{.Config.Image}}' "$ctr")
  docker rm -f "$WATCH_CTR" >/dev/null 2>&1 || true
  echo "Waiting for the first report (every 5 s)..."
  docker run --rm --name "$WATCH_CTR" --network cold-chain_cloud_net \
    -e MQTT_HOST=mosquitto -e MQTT_INGEST_USER -e MQTT_INGEST_PASSWORD \
    "$image" truck-watch --every 5 --from-first-seen \
  | awk '
      NF == 0 { printf "\033[H\033[2J"; printf "%s", block; fflush(); block = ""; next }
      { block = block $0 "\n" }'
}

# One line per stored reading; redeliveries that hit ON CONFLICT DO NOTHING
# (rows affected 0) are called out. Warnings and errors pass through.
pane_ingest() {
  if [ "${DEMO_INGEST_RAW:-0}" = 1 ]; then
    exec docker compose logs -f --no-log-prefix --since 10s cargo-ingest
  fi
  docker compose logs -f -t --no-log-prefix --since 10s cargo-ingest 2>&1 \
  | sed -u -n -E \
      -e 's/^([0-9-]+T[0-9:]{8})[^ ]* .*Persisted telemetry for ([^,]+), seq ([0-9]+)\. Rows affected: 0.*/\1  \2  seq \3  DUPLICATE, skipped/p' \
      -e 's/^([0-9-]+T[0-9:]{8})[^ ]* .*Persisted telemetry for ([^,]+), seq ([0-9]+)\. Rows affected: [0-9]+.*/\1  \2  seq \3  stored/p' \
      -e '/(fail|crit|warn): |Exception/p' \
  | TZ=$TZ_SHOW gawk '
      # docker log time (UTC) -> HH:MM:SS Eastern, to match the database pane
      match($0, /^[0-9-]+T[0-9:]+(\.[0-9]+)?Z?/) {
        ts = substr($0, 1, 19)
        $0 = strftime("%H:%M:%S", mktime(gensub(/[-T:]/, " ", "g", ts), 1)) substr($0, RLENGTH + 1)
      }
      { print; fflush() }'
}

# Readings stored since the demo started, per truck, every 5 s.
pane_db() {
  local start=${DEMO_START:?}
  while true; do
    out=$(psql_q -v start="$start" -v tz="$TZ_SHOW" <<'SQL' 2>&1
SELECT truck_id AS truck,
       count(*) AS rows,
       count(*) FILTER (WHERE buffered) AS buffered,
       to_char(max(event_time) AT TIME ZONE :'tz', 'HH24:MI:SS') AS last_reading,
       round(extract(epoch FROM max(received_at - event_time)))::int AS max_late_s
FROM readings
WHERE received_at >= :'start'
GROUP BY truck_id
ORDER BY truck_id;

SELECT count(*) AS total_rows,
       count(*) - count(DISTINCT (truck_id, boot_id, seq)) AS duplicate_rows
FROM readings
WHERE received_at >= :'start';
SQL
)
    printf '\033[H\033[2J%s\n' "Readings stored since $(TZ=$TZ_SHOW date -d "$start" +%H:%M:%S) (times are Eastern)"
    printf '%s\n' "$out"
    sleep 5
  done
}

# ------------------------------------------------------------- narrator

B=$'\033[1m' DIM=$'\033[2m' CYAN=$'\033[36m' OFF=$'\033[0m'
CUT=0

step() {
  printf '\033[H\033[2J%s%sStep %s of 6: %s%s\n\n' "$B" "$CYAN" "$1" "$2" "$OFF"
}
say() { printf '%s\n' "$@"; echo; }
run() { printf '%s$ %s%s\n' "$DIM" "$*" "$OFF"; "$@" || true; echo; }
# psql only fills in :'var' for SQL read from stdin, not from -c.
sql() {
  printf '%s%s%s\n' "$DIM" "$1" "$OFF"
  psql_q -v tz="$TZ_SHOW" -v start="${DEMO_START:?}" <<<"$1" || true
  echo
}
next() { read -r -p "${B}Enter${OFF} to $1 " _ </dev/tty; }
countdown() {
  local i
  for ((i = $1; i > 0; i--)); do printf '\r%s %3ds ' "$2" "$i"; sleep 1; done
  printf '\r%-60s\n' "$2 done."
}
pretty_json() { python3 -m json.tool 2>/dev/null || cat; }

cleanup() {
  if [ "$CUT" = 1 ]; then sh scripts/outage.sh restore || true; fi
  docker rm -f "$WATCH_CTR" >/dev/null 2>&1 || true
}

pane_narrate() {
  trap cleanup EXIT
  trap 'exit 130' INT TERM

  step 1 "The pipeline is running"
  run docker compose ps --format 'table {{.Service}}\t{{.Status}}'
  say "12 simulated trucks each send a reading every 10 seconds to the Mosquitto" \
      "broker. Ingest checks each message and stores it in PostgreSQL; the REST API" \
      "reads it back out." \
      "" \
      "Top left: what the broker sees, per truck. Top right: ingest storing each" \
      "reading. Bottom left: what is in the database."
  next "see one reading"

  step 2 "One reading, as a truck sends it"
  printf '%s$ mosquitto_sub -t wvicba/v1/trucks/+/telemetry -C 1%s\n' "$DIM" "$OFF"
  docker compose exec -T mosquitto mosquitto_sub -h localhost \
    -u "$MQTT_INGEST_USER" -P "$MQTT_INGEST_PASSWORD" \
    -t 'wvicba/v1/trucks/+/telemetry' -C 1 -W 30 | pretty_json || true
  echo
  say "boot_id + seq identify the reading, so a resent copy can be recognized." \
      "event_time is when it was measured, not when it arrived."
  next "look at the database"

  step 3 "Every reading lands in the database"
  sql "SELECT truck_id, seq,
       to_char(event_time AT TIME ZONE :'tz', 'HH24:MI:SS') AS measured,
       cargo_temp_c, buffered
FROM readings ORDER BY received_at DESC LIMIT 5;"
  say "Watch the rows climb in the bottom-left pane as readings arrive."
  next "cut the trucks' network"

  step 4 "Cut the trucks' network"
  run sh scripts/outage.sh cut
  CUT=1
  say "The trucks keep measuring and save every reading in their own SQLite" \
      "buffer. Nothing reaches the broker, so the database rows stop growing." \
      "After about 45 seconds the broker marks every truck offline (its Last Will)."
  countdown 60 "Outage"
  next "restore the network"

  step 5 "Restore the network"
  run sh scripts/outage.sh restore
  CUT=0
  say "The trucks reconnect and replay their buffers, oldest first. Watch" \
      "'buffered' rise in truck-watch and in the database, while gaps and" \
      "dups stay at 0."
  countdown 30 "Replay"
  next "check the results"

  step 6 "Nothing lost, nothing stored twice"
  sql "SELECT count(*) AS readings,
       count(*) FILTER (WHERE buffered) AS arrived_late,
       count(*) - count(DISTINCT (truck_id, boot_id, seq)) AS duplicate_rows
FROM readings WHERE received_at >= :'start';"
  printf '%s$ curl https://%s/api/trucks%s\n' "$DIM" "$DOMAIN" "$OFF"
  curl -sk --max-time 10 "https://$DOMAIN/api/trucks" | pretty_json | head -n 20 || true
  echo
  say "truck-watch shows 0 gaps (nothing lost) and the database shows 0" \
      "duplicate rows (nothing stored twice). The API serves the stored data."
  next "end the demo"
  cleanup
  tmux kill-session -t "$SESSION"
}

# --------------------------------------------------------------- launch

launch() {
  command -v tmux >/dev/null || { echo "tmux is not installed: sudo dnf install -y tmux" >&2; exit 1; }
  if tmux has-session -t "$SESSION" 2>/dev/null; then exec tmux attach -t "$SESSION"; fi
  [ -n "$(docker compose ps -q truck-sim)" ] || { echo "truck-sim is not running: docker compose up -d" >&2; exit 1; }

  if [ "$(tput cols)" -lt 180 ]; then
    echo "Note: the panes read best in a terminal at least 180 columns wide (maximize the window)."
    sleep 2
  fi

  local env="DEMO_START=$(date -u +%Y-%m-%dT%H:%M:%SZ) DEMO_INGEST_RAW=${DEMO_INGEST_RAW:-0}"
  local watch ingest db narrator
  # Pane ids, not indexes or "the current pane", so titles land on the right pane.
  watch=$(tmux new-session -d -P -F '#{pane_id}' -s "$SESSION" -x "$(tput cols)" -y "$(tput lines)" \
    "$env bash '$SELF' pane-watch")
  tmux set -t "$SESSION" remain-on-exit on
  tmux set -t "$SESSION" mouse on
  tmux set -t "$SESSION" pane-border-status top
  tmux set -t "$SESSION" allow-rename off
  ingest=$(tmux split-window -h -P -F '#{pane_id}' -t "$watch" "$env bash '$SELF' pane-ingest")
  db=$(tmux split-window -v -P -F '#{pane_id}' -t "$watch" "$env bash '$SELF' pane-db")
  narrator=$(tmux split-window -v -P -F '#{pane_id}' -t "$ingest" "$env bash '$SELF' pane-narrate")
  tmux select-pane -t "$watch" -T "truck-watch (broker side)"
  tmux select-pane -t "$ingest" -T "cargo-ingest"
  tmux select-pane -t "$db" -T "database"
  tmux select-pane -t "$narrator" -T "narrator"
  exec tmux attach -t "$SESSION"
}

case "${1:-}" in
  "")           launch ;;
  pane-watch)   pane_watch ;;
  pane-ingest)  pane_ingest ;;
  pane-db)      pane_db ;;
  pane-narrate) pane_narrate ;;
  *)            echo "usage: $0" >&2; exit 2 ;;
esac
