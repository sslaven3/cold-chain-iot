#!/usr/bin/env bash
# Live split-screen demo of the pipeline for check-ins. Run it on the VPS from the
# project folder (needs tmux: sudo dnf install -y tmux):
#   bash scripts/demo.sh
# Four panes update live while the narrator pane (bottom right) walks through the
# steps; press Enter to advance. The last step closes the session.
# The outage takes one truck offline with the simulator's control API (its modem),
# while the rest keep reporting. DEMO_OUTAGE=fleet cuts every truck's network instead.
# DEMO_TRUCK picks the truck (default TRK-04).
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
CONTROL=http://127.0.0.1:8090     # simulator control API, localhost only
STEPS=7
# A reading counts as late if it reached the database more than this many seconds
# after it was measured. Live readings take well under a second; trucks send every 10 s.
LATE_S=15
TRUCK=${DEMO_TRUCK:-TRK-04}
FLEET=0
[ "${DEMO_OUTAGE:-truck}" = fleet ] && FLEET=1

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
    out=$(psql_q -v start="$start" -v tz="$TZ_SHOW" -v late="$LATE_S" <<'SQL' 2>&1
SELECT truck_id AS truck,
       count(*) AS rows,
       count(*) FILTER (WHERE received_at - event_time > make_interval(secs => :late)) AS late,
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
  printf '\033[H\033[2J%s%sStep %s of %s: %s%s\n\n' "$B" "$CYAN" "$1" "$STEPS" "$2" "$OFF"
}
say() { printf '%s\n' "$@"; echo; }
run() { printf '%s$ %s%s\n' "$DIM" "$*" "$OFF"; "$@" || true; echo; }
# psql only fills in :'var' for SQL read from stdin, not from -c.
sql() {
  printf '%s%s%s\n' "$DIM" "$1" "$OFF"
  psql_q -v tz="$TZ_SHOW" -v start="${DEMO_START:?}" -v late="$LATE_S" <<<"$1" || true
  echo
}
next() { read -r -p "${B}Enter${OFF} to $1 " _ </dev/tty; }
countdown() {
  local i
  for ((i = $1; i > 0; i--)); do printf '\r%s %3ds ' "$2" "$i"; sleep 1; done
  printf '\r%-60s\n' "$2 done."
}
pretty_json() { python3 -m json.tool 2>/dev/null || cat; }
api() {
  printf '%s$ curl https://%s/api%s%s\n' "$DIM" "$DOMAIN" "$1" "$OFF"
  curl -sk --max-time 10 "https://$DOMAIN/api$1" | pretty_json | head -n "${2:-20}" || true
  echo
}
modem() {
  printf '%s$ curl -X POST %s/trucks/%s/modem/%s%s\n' "$DIM" "$CONTROL" "$TRUCK" "$1" "$OFF"
  curl -s --max-time 10 -X POST "$CONTROL/trucks/$TRUCK/modem/$1" || true
  echo; echo
}

OUTAGE_AT=0   # epoch seconds when the outage started
outage_start() {
  OUTAGE_AT=$(date +%s)
  if [ "$FLEET" = 1 ]; then run sh scripts/outage.sh cut; else modem offline; fi
  CUT=1
}
outage_end() {
  if [ "$FLEET" = 1 ]; then run sh scripts/outage.sh restore; else modem online; fi
  CUT=0
}

cleanup() {
  if [ "$CUT" = 1 ]; then
    if [ "$FLEET" = 1 ]; then sh scripts/outage.sh restore || true
    else curl -s --max-time 10 -X POST "$CONTROL/trucks/$TRUCK/modem/online" >/dev/null || true; fi
  fi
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
       cargo_temp_c,
       round(extract(epoch FROM received_at - event_time)::numeric, 1) AS late_s
FROM readings ORDER BY received_at DESC LIMIT 5;"
  say "Watch the rows climb in the bottom-left pane as readings arrive."
  if [ "$FLEET" = 1 ]; then next "cut every truck's network"; else next "take $TRUCK offline"; fi

  if [ "$FLEET" = 1 ]; then
    step 4 "Cut every truck's network"
    outage_start
    say "All ${NUM_TRUCKS:-12} trucks lose their connection at once. They keep measuring and save" \
        "every reading in their own SQLite buffer. Nothing reaches the broker, so the" \
        "database rows stop growing. After about 45 seconds the broker marks every" \
        "truck offline (its Last Will)."
  else
    step 4 "$TRUCK loses signal"
    outage_start
    say "The simulator turns off $TRUCK's modem. The truck keeps measuring and saves" \
        "every reading in its own SQLite buffer. The broker publishes its Last Will" \
        "right away, so truck-watch shows $TRUCK offline while the other trucks keep" \
        "reporting." \
        "" \
        "On the dashboard (https://$DOMAIN), the Trucks page shows $TRUCK as Silent" \
        "after 30 seconds. Silent is amber, never green: no data is not safe."
  fi
  countdown 60 "Outage"
  next "bring the signal back"

  step 5 "The signal comes back"
  outage_end
  say "Reconnected trucks replay their buffers, oldest first. Watch 'buffered'" \
      "rise in truck-watch and 'late' in the database pane, while gaps and dups" \
      "stay at 0. The dashboard shows Catching up, then Reporting."
  countdown 30 "Replay"
  next "check the results"

  step 6 "Nothing lost, nothing stored twice"
  sql "SELECT count(*) AS readings,
       count(*) FILTER (WHERE received_at - event_time > make_interval(secs => :late)) AS arrived_late,
       count(*) - count(DISTINCT (truck_id, boot_id, seq)) AS duplicate_rows
FROM readings WHERE received_at >= :'start';"
  say "arrived_late counts readings that reached the database more than ${LATE_S} s" \
      "after they were measured: the ones saved during the outage. truck-watch" \
      "shows 0 gaps (nothing lost), and the database shows 0 duplicate rows."
  next "read it back through the API"

  step 7 "The API and dashboard serve the stored data"
  # Readings measured during the outage: newest first, up to 30 s after it began.
  api "/readings?truckId=$TRUCK&to=$(date -u -d "@$((OUTAGE_AT + 30))" +%Y-%m-%dT%H:%M:%SZ)&limit=2" 52
  say "Two readings $TRUCK measured during the outage. eventTime is when it measured" \
      "them and receivedAt is when they were stored, about a minute later, after" \
      "the signal came back. The dashboard's charts are built from this endpoint." \
      "" \
      "On the dashboard, open Shipments and pick one to see its temperature chart" \
      "in °F, its excursions, and any No Data periods."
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

  # Panes start in tmux's environment, not this shell's, so settings are passed here.
  local env
  env="DEMO_START=$(date -u +%Y-%m-%dT%H:%M:%SZ) DEMO_INGEST_RAW=${DEMO_INGEST_RAW:-0}"
  env+=" DEMO_TRUCK=$TRUCK DEMO_OUTAGE=${DEMO_OUTAGE:-truck}"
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
