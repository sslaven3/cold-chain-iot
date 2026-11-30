#!/usr/bin/env bash
# Live split-screen demo of the pipeline for check-ins. Run it on the VPS from the
# project folder (needs tmux: sudo dnf install -y tmux):
#   bash scripts/demo.sh
# Four panes update live while the narrator pane (bottom right) walks through the
# steps; press Enter to advance. The last step closes the session.
# The outage takes one truck offline with the simulator's control API (its modem),
# while the rest keep reporting. DEMO_OUTAGE=fleet cuts every truck's network instead.
# DEMO_TRUCK picks the truck (default TRK-04).
# Then the headline (DEMO_HEAT=0 skips it): the live fleet pauses for a one-off run at
# 60x where TRK-07's cargo heat-soaks past the can limit while its modem is off. Only
# the replayed readings show it, so the processor flags it as retroactive. It needs the
# eval harness venv (eval/README.md) and takes about 4 minutes.
#   ┌──────────────────────────┬──────────────────────────┐
#   │ truck-watch (broker side)│ cargo-ingest log         │
#   ├──────────────────────────┼──────────────────────────┤
#   │ database                 │ narrator                 │
#   └──────────────────────────┴──────────────────────────┘
# Ctrl+B then D detaches and leaves it running; bash scripts/demo.sh reattaches.
# Ctrl+B then Q, then a pane number, says which pane is which.
# DEMO_INGEST_RAW=1 shows the ingest log unfiltered.
# DEMO_LAYOUT=compact keeps only the narrator and database panes, stacked, to fit half a
# screen beside the dashboard (one screen, e.g. a laptop). The default, auto, picks it
# when the terminal is under 180 columns; DEMO_LAYOUT=full forces the four panes.
set -euo pipefail

cd "$(dirname "$0")/.."
SESSION=cold-chain-demo
SELF="$PWD/scripts/demo.sh"
WATCH_CTR=cold-chain-demo-watch
TZ_SHOW=America/New_York
CONTROL=http://127.0.0.1:8090     # simulator control API, localhost only
COMPACT=${DEMO_COMPACT:-0}   # set by launch() from DEMO_LAYOUT
HEAT=${DEMO_HEAT:-1}
STEPS=$((7 + 2 * HEAT))
EVAL_PY=eval/.venv/bin/python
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

# Readings stored since the demo started, per truck, every 5 s. The heat-soak run's
# readings are dated 2025 (more than a day before the start), so the table leaves them
# out, or every truck would look about two years late; the totals count them separately.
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
  AND event_time >= :'start'::timestamptz - interval '1 day'
GROUP BY truck_id
ORDER BY truck_id;

SELECT count(*) FILTER (WHERE event_time >= :'start'::timestamptz - interval '1 day') AS total_rows,
       count(*) - count(DISTINCT (truck_id, boot_id, seq)) AS duplicate_rows,
       count(*) FILTER (WHERE event_time < :'start'::timestamptz - interval '1 day') AS heat_run_rows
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
# One MQTT reading, one field per line, short enough for the compact narrator pane.
reading_summary() {
  python3 -c '
import json, sys, textwrap
m = json.load(sys.stdin)
keep = ("truck_id", "boot_id", "seq", "event_time", "sent_time", "buffered",
        "cargo_temp_c", "ambient_temp_c", "door_open", "gps", "buffer_depth")
for k in keep:
    if k in m:
        print("  %-15s %s" % (k, json.dumps(m[k], separators=(",", ":"))))
rest = [k for k in m if k not in keep]
if rest:
    print(textwrap.fill("(and " + ", ".join(rest) + ")", 76,
                        initial_indent="  ", subsequent_indent="   "))
' 2>/dev/null || echo "(no reading)"
}
# Readings from the API as a small table.
readings_table() {
  python3 -c '
import json, sys
d = json.load(sys.stdin)
rows = d if isinstance(d, list) else d.get("items", [])
print("  %6s  %-20s  %-20s  %-8s  %s" % ("seq", "eventTime", "receivedAt", "buffered", "cargoTempC"))
for r in rows:
    print("  %6s  %-20s  %-20s  %-8s  %s" % (r["seq"], r["eventTime"][:19] + "Z",
          r["receivedAt"][:19] + "Z", str(r["buffered"]).lower(), r["cargoTempC"]))
' 2>/dev/null || echo "(API call failed)"
}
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

HEAT_PID=""
cleanup() {
  if [ -n "$HEAT_PID" ] && kill -0 "$HEAT_PID" 2>/dev/null; then
    # SIGINT lets the harness restart the live fleet itself (its finally block).
    kill -INT "$HEAT_PID" 2>/dev/null || true
    wait "$HEAT_PID" 2>/dev/null || true
    docker ps -q --filter label=com.docker.compose.oneoff=True \
      --filter label=com.docker.compose.service=truck-sim | xargs -r docker rm -f >/dev/null || true
    docker compose start truck-sim >/dev/null 2>&1 || true
  fi
  if [ "$CUT" = 1 ]; then
    if [ "$FLEET" = 1 ]; then sh scripts/outage.sh restore || true
    else curl -s --max-time 10 -X POST "$CONTROL/trucks/$TRUCK/modem/online" >/dev/null || true; fi
  fi
  docker rm -f "$WATCH_CTR" >/dev/null 2>&1 || true
}

# Progress of the heat-soak run, in the run's own simulated clock (0:00 = departure).
# During the outage TRK-07's rows stop growing and its last stored temperature is still
# under the limit; after reconnect the replayed rows arrive and the excursion appears.
heat_status() {
  psql_q -v id="$1" -v tz="$TZ_SHOW" <<'SQL'
WITH s AS (SELECT departed_at AS t0, arrived_at AS t1 FROM shipments WHERE shipment_id = :'id'),
clock AS (
  SELECT max(r.event_time) AS t FROM readings r, s
  WHERE r.truck_id = 'TRK-01' AND r.event_time >= s.t0 AND r.event_time < s.t1),
t7 AS (
  SELECT count(*) AS n, count(*) FILTER (WHERE r.buffered) AS replayed, max(r.event_time) AS last
  FROM readings r, s
  WHERE r.truck_id = 'TRK-07' AND r.event_time >= s.t0 AND r.event_time < s.t1),
last7 AS (
  SELECT (SELECT max(x) FROM unnest(r.cargo_temp_c) x) AS cargo
  FROM readings r, t7 WHERE r.truck_id = 'TRK-07' AND r.event_time = t7.last LIMIT 1)
SELECT to_char(clock.t - s.t0, 'FMHH24:MI') AS run_clock,
       t7.n AS trk07_rows, t7.replayed AS trk07_replayed,
       to_char(t7.last - s.t0, 'FMHH24:MI') AS trk07_last_reading,
       round(last7.cargo::numeric, 1) AS trk07_cargo_c
FROM s CROSS JOIN clock CROSS JOIN t7 LEFT JOIN last7 ON true;

SELECT e.excursion_type AS excursion, e.detection,
       to_char(e.started_at - s.departed_at, 'FMHH24:MI') AS began_at,
       round(e.peak_value::numeric, 1) AS peak_c,
       to_char(e.detected_at AT TIME ZONE :'tz', 'HH24:MI:SS') AS detected
FROM excursions e JOIN shipments s USING (shipment_id)
WHERE e.shipment_id = :'id';

SELECT verdict, array_to_string(flag_types, ', ') AS flags
FROM shipments WHERE shipment_id = :'id';
SQL
}

HEAT_LOG=""
HEAT_ID=""
heat_run() {
  HEAT_LOG=$(mktemp)
  printf '%s$ coldchain-eval demo --speed 60%s\n' "$DIM" "$OFF"
  # The run's shipment is created through the API (write key from .env); scoring
  # reads the database directly.
  EVAL_DATABASE_URL="postgresql://$POSTGRES_USER:$POSTGRES_PASSWORD@127.0.0.1:5432/$POSTGRES_DB" \
    EVAL_API_URL="https://$DOMAIN/api" EVAL_API_KEY="${API_WRITE_KEY:-}" \
    PYTHONPATH=eval/src "$EVAL_PY" -u -m coldchain_eval.cli demo --speed 60 >"$HEAT_LOG" 2>&1 &
  HEAT_PID=$!
  printf '\e7'   # save the cursor: each refresh redraws from here down
  local t=0
  while kill -0 "$HEAT_PID" 2>/dev/null; do
    [ -n "$HEAT_ID" ] || HEAT_ID=$(grep -o -m1 'EVAL-[A-Z0-9_]*' "$HEAT_LOG" || true)
    printf '\e8\e[J'
    if [ -n "$HEAT_ID" ]; then
      printf '%s  (%ss)\n' "$HEAT_ID" "$t"
      heat_status "$HEAT_ID" 2>&1 || true
    else
      printf 'Stopping the live fleet and starting the run... (%ss)\n' "$t"
    fi
    sleep 2; t=$((t + 2))
  done
  wait "$HEAT_PID" || echo "The run failed: see $HEAT_LOG"
  HEAT_PID=""
  printf '\e8\e[J'
  if [ -n "$HEAT_ID" ]; then heat_status "$HEAT_ID" 2>&1 || true; fi
  grep -E 'lost .* duplicates' "$HEAT_LOG" || tail -n 5 "$HEAT_LOG"
  echo
}

pane_narrate() {
  trap cleanup EXIT
  trap 'exit 130' INT TERM

  step 1 "The pipeline is running"
  run docker compose ps --format 'table {{.Service}}\t{{.Status}}'
  say "12 simulated trucks each send a reading every 10 seconds to the Mosquitto" \
      "broker. Ingest checks each message and stores it in PostgreSQL; the REST API" \
      "reads it back out."
  if [ "$COMPACT" = 1 ]; then
    say "Below: the readings in the database, per truck. Put the dashboard" \
        "(https://$DOMAIN) beside this window."
  else
    say "Top left: what the broker sees, per truck. Top right: ingest storing each" \
        "reading. Bottom left: what is in the database."
  fi
  next "see one reading"

  step 2 "One reading, as a truck sends it"
  printf '%s$ mosquitto_sub -t wvicba/v1/trucks/+/telemetry -C 1%s\n' "$DIM" "$OFF"
  docker compose exec -T mosquitto mosquitto_sub -h localhost \
    -u "$MQTT_INGEST_USER" -P "$MQTT_INGEST_PASSWORD" \
    -t 'wvicba/v1/trucks/+/telemetry' -C 1 -W 30 | reading_summary || true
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
  say "Watch the rows climb in the database pane as readings arrive."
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
        "right away, marking $TRUCK offline, while the other trucks keep reporting." \
        "In the database pane its rows stop growing." \
        "" \
        "On the dashboard (https://$DOMAIN), the Trucks page shows $TRUCK as Silent" \
        "after 30 seconds. Silent is amber, never green: no data is not safe."
  fi
  countdown 60 "Outage"
  next "bring the signal back"

  step 5 "The signal comes back"
  outage_end
  if [ "$COMPACT" = 1 ]; then
    say "Reconnected trucks replay their buffers, oldest first. In the database pane," \
        "'late' jumps for the replayed readings and the rows catch up with the other" \
        "trucks."
  else
    say "Reconnected trucks replay their buffers, oldest first. Watch 'buffered'" \
        "rise in truck-watch and 'late' in the database pane, while gaps and dups" \
        "stay at 0."
  fi
  say "On the dashboard $TRUCK turns back to Reporting. (It shows Catching up only" \
      "while saved readings are still arriving: a minute's backlog takes a second.)"
  countdown 30 "Replay"
  next "check the results"

  step 6 "Nothing lost, nothing stored twice"
  sql "SELECT count(*) AS readings,
       count(*) FILTER (WHERE received_at - event_time > make_interval(secs => :late))
         AS arrived_late,
       count(*) - count(DISTINCT (truck_id, boot_id, seq)) AS duplicate_rows
FROM readings WHERE received_at >= :'start';"
  say "arrived_late counts readings that reached the database more than ${LATE_S} s" \
      "after they were measured: the ones saved during the outage."
  if [ "$COMPACT" = 1 ]; then
    say "$TRUCK has as many rows as the other trucks (nothing lost), and there are" \
        "0 duplicate rows."
  else
    say "truck-watch shows 0 gaps (nothing lost), and the database shows 0 duplicate rows."
  fi
  next "read it back through the API"

  step 7 "The API and dashboard serve the stored data"
  # Readings measured during the outage: newest first, up to 30 s after it began.
  local path
  path="/readings?truckId=$TRUCK&to=$(date -u -d "@$((OUTAGE_AT + 30))" +%Y-%m-%dT%H:%M:%SZ)&limit=2"
  printf '%s$ curl https://%s/api%s%s\n' "$DIM" "$DOMAIN" "$path" "$OFF"
  curl -sk --max-time 10 "https://$DOMAIN/api$path" | readings_table
  echo
  say "Two readings $TRUCK measured during the outage. eventTime is when it measured" \
      "them and receivedAt is when they were stored, about a minute later, after" \
      "the signal came back. The dashboard's charts are built from this endpoint." \
      "" \
      "On the dashboard, open Shipments and pick one to see its temperature chart" \
      "in °F, its excursions, and any No Data periods."
  if [ "$HEAT" = 1 ]; then
    next "run the heat soak"

    step 8 "Headline: a heat soak while TRK-07 is offline"
    say "The live fleet pauses, and a one-off fleet replays a hot afternoon at 60x" \
        "(1 s = 1 sim minute). 0:10 TRK-07 parks in the sun, 1:10 its modem goes off," \
        "~1:15 its cargo passes 29.4 °C (85 °F), 2:10 the modem is back, 2:40 the end." \
        "Offline, the cargo stalls below the limit and the verdict says Incomplete" \
        "(never Not Flagged); the replay brings in the excursion and it turns Flagged." \
        "(The run is dated 2025: the database pane counts it as heat_run_rows.)"
    heat_run
    next "see how it was caught"

    step 9 "Caught after reconnect"
    # The API's excursion only (the whole shipment pushes this step's text off a
    # compact narrator pane), then the explanation, so it stays on screen.
    if [ -n "$HEAT_ID" ]; then
      printf '%s$ curl https://%s/api/shipments/%s%s\n' \
        "$DIM" "$DOMAIN" "$HEAT_ID" "$OFF"
      curl -sk --max-time 10 "https://$DOMAIN/api/shipments/$HEAT_ID" | python3 -c '
import json, sys
s = json.load(sys.stdin)
print("  %-20s %s (%s)" % ("verdict", s["verdict"], ", ".join(s["flagTypes"]) or "no flags"))
keys = ("excursionType", "detection", "startedAt", "detectedAt", "peakValue", "dataCompletenessPct")
for e in s["excursions"]:
    for k in keys:
        print("  %-20s %s" % (k, e.get(k)))
' 2>/dev/null || echo "(API call failed)"
      echo
    fi
    say "detection = retroactive: the processor found the excursion only in readings" \
        "the truck saved while offline and replayed. startedAt is when the cargo really" \
        "crossed the limit, inside the outage; detectedAt is when the data arrived."
    say "The verdict is Flagged (heat). It read Incomplete / Unable to Verify while" \
        "the data was missing: missing data is never reported as Not Flagged."
    if [ -n "$HEAT_ID" ]; then
      say "On the dashboard: https://$DOMAIN/shipments/$HEAT_ID" \
          "The chart marks the excursion. It is still ongoing at arrival, and the run" \
          "is dated 2025, so 'Found' reads hundreds of days after it started."
    fi
  fi
  next "end the demo"
  cleanup
  tmux kill-session -t "$SESSION"
}

# --------------------------------------------------------------- launch

launch() {
  command -v tmux >/dev/null || { echo "tmux is not installed: sudo dnf install -y tmux" >&2; exit 1; }
  if tmux has-session -t "$SESSION" 2>/dev/null; then exec tmux attach -t "$SESSION"; fi
  [ -n "$(docker compose ps -q truck-sim)" ] || { echo "truck-sim is not running: docker compose up -d" >&2; exit 1; }
  if [ "$HEAT" = 1 ] && [ ! -x "$EVAL_PY" ]; then
    echo "The heat-soak steps need the eval venv ($EVAL_PY, see eval/README.md)." >&2
    echo "Set DEMO_HEAT=0 to run without them." >&2
    exit 1
  fi
  if [ "$HEAT" = 1 ] && [ -z "${API_WRITE_KEY:-}" ]; then
    echo "The heat-soak steps create their shipment through the API and need API_WRITE_KEY" >&2
    echo "in .env (see .env.example), then: docker compose up -d cargo-api" >&2
    echo "Set DEMO_HEAT=0 to run without them." >&2
    exit 1
  fi

  local cols
  cols=$(tput cols)
  case "${DEMO_LAYOUT:-auto}" in
    full)    COMPACT=0 ;;
    compact) COMPACT=1 ;;
    auto)    COMPACT=$(( cols < 180 )) ;;
    *)       echo "DEMO_LAYOUT must be auto, full, or compact" >&2; exit 2 ;;
  esac
  if [ "$COMPACT" = 1 ]; then
    echo "Compact layout (narrator and database only), for half a screen beside the dashboard."
    echo "DEMO_LAYOUT=full forces the four-pane layout (needs about 180 columns)."
    sleep 2
  fi

  # Panes start in tmux's environment, not this shell's, so settings are passed here.
  local env
  env="DEMO_START=$(date -u +%Y-%m-%dT%H:%M:%SZ) DEMO_INGEST_RAW=${DEMO_INGEST_RAW:-0}"
  env+=" DEMO_TRUCK=$TRUCK DEMO_OUTAGE=${DEMO_OUTAGE:-truck} DEMO_HEAT=$HEAT DEMO_COMPACT=$COMPACT"
  local first watch ingest db narrator
  # Pane ids, not indexes or "the current pane", so titles land on the right pane.
  if [ "$COMPACT" = 1 ]; then first=pane-narrate; else first=pane-watch; fi
  first=$(tmux new-session -d -P -F '#{pane_id}' -s "$SESSION" -x "$cols" -y "$(tput lines)" \
    "$env bash '$SELF' $first")
  tmux set -t "$SESSION" remain-on-exit on
  tmux set -t "$SESSION" mouse on
  tmux set -t "$SESSION" pane-border-status top
  tmux set -t "$SESSION" allow-rename off
  if [ "$COMPACT" = 1 ]; then
    #   ┌─────────────┐
    #   │ narrator    │
    #   ├─────────────┤
    #   │ database    │  (12 trucks + totals: about 20 lines)
    #   └─────────────┘
    narrator=$first
    # 20 lines shows every truck; a short window gives the narrator 60% instead.
    local db_size=20
    [ "$(tput lines)" -ge 46 ] || db_size=40%
    db=$(tmux split-window -v -l "$db_size" -P -F '#{pane_id}' -t "$narrator" "$env bash '$SELF' pane-db")
    tmux select-pane -t "$narrator" -T "narrator"
    tmux select-pane -t "$db" -T "database"
    tmux select-pane -t "$narrator"
  else
    watch=$first
    ingest=$(tmux split-window -h -P -F '#{pane_id}' -t "$watch" "$env bash '$SELF' pane-ingest")
    db=$(tmux split-window -v -P -F '#{pane_id}' -t "$watch" "$env bash '$SELF' pane-db")
    narrator=$(tmux split-window -v -P -F '#{pane_id}' -t "$ingest" "$env bash '$SELF' pane-narrate")
    tmux select-pane -t "$watch" -T "truck-watch (broker side)"
    tmux select-pane -t "$ingest" -T "cargo-ingest"
    tmux select-pane -t "$db" -T "database"
    tmux select-pane -t "$narrator" -T "narrator"
  fi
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
