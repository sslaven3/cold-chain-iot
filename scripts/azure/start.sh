#!/usr/bin/env sh
# Brings the stack back after stop.sh: recreates the Event Grid namespace with the same
# name (so its host name doesn't change), starts the database and waits for it, then
# starts the apps (activates each revision and scales it up). About 7 minutes, mostly the
# database. Costs about $0.20 an hour while running.
set -eu
. "$(dirname "$0")/lib.sh"
require_login

say "Event Grid namespace $NS"
eventgrid_up
EG_HOST=$(eg_host)
echo "MQTT broker: $EG_HOST:8883"

say "Starting PostgreSQL $PG"
state=$(az postgres flexible-server show -g "$RG" -n "$PG" --query state -o tsv)
[ "$state" = Stopped ] && az postgres flexible-server start -g "$RG" -n "$PG" -o none
until [ "$(az postgres flexible-server show -g "$RG" -n "$PG" --query state -o tsv)" = Ready ]; do sleep 10; done
echo "Ready."

say "Starting the apps"
# cargo-api first: the dashboard's nginx resolves it when it starts.
for entry in $APPS; do
  name=${entry%%:*}; replicas=${entry#*:}
  start_app "$name" "$replicas" && echo "$name: $replicas"
done

URL=$(az containerapp show -g "$RG" -n web --query properties.configuration.ingress.fqdn -o tsv)
say "Running"
echo "Dashboard: https://$URL"
echo "About \$0.20 an hour while running. When you're done: sh scripts/azure/stop.sh"
