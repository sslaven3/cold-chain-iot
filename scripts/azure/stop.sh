#!/usr/bin/env sh
# Takes the Azure stack down to almost no cost between sessions: stops every app (scales
# it to 0 and deactivates its revision; see stop_app in lib.sh), stops the database, and
# deletes the Event Grid namespace (it can't be stopped and costs about $30 a month while
# it exists). What's left costs a few dollars a month, mostly database storage, plus the
# registry (about $0.17 a day).
#
# Azure restarts a stopped database on its own after 7 days. For a longer break, run
# teardown.sh instead. Bring everything back with start.sh.
set -eu
. "$(dirname "$0")/lib.sh"
require_login

say "Stopping the apps"
for entry in $APPS; do
  name=${entry%%:*}
  az containerapp show -g "$RG" -n "$name" -o none 2>/dev/null && stop_app "$name" && echo "$name: stopped"
done

say "Stopping PostgreSQL $PG"
state=$(az postgres flexible-server show -g "$RG" -n "$PG" --query state -o tsv 2>/dev/null || echo missing)
case "$state" in
  Ready) az postgres flexible-server stop -g "$RG" -n "$PG" -o none && echo "Stopped." ;;
  *) echo "Database is $state; leaving it." ;;
esac

say "Deleting Event Grid namespace $NS"
if az eventgrid namespace show -g "$RG" -n "$NS" -o none 2>/dev/null; then
  az eventgrid namespace delete -g "$RG" -n "$NS" --yes -o none && echo "Deleted (start.sh recreates it)."
else
  echo "Already gone."
fi

say "Stopped"
echo "Still billed: database storage (~\$4/month) and the registry (~\$0.17/day)."
echo "Bring it back: sh scripts/azure/start.sh. Remove everything: sh scripts/azure/teardown.sh"
