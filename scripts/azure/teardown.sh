#!/usr/bin/env sh
# Deletes the whole Azure stack: the resource group and everything in it (apps,
# database and its data, registry and images, Event Grid namespace, logs). Nothing is
# billed afterwards. Can't be undone; up.sh builds it again from scratch.
#
# Keeps scripts/azure/out/ (state and certificates), so a later up.sh reuses the same
# names and CA. Delete that folder too for a completely fresh start.
set -eu
. "$(dirname "$0")/lib.sh"
require_login

if ! az group show -n "$RG" -o none 2>/dev/null; then
  echo "Resource group $RG doesn't exist; nothing to delete."
  exit 0
fi
echo "This permanently deletes resource group $RG and everything in it:"
echo "  apps:      $(az containerapp list -g "$RG" --query '[].name' -o tsv | tr '\n' ' ')"
echo "  database:  $PG (and all its data)"
echo "  registry:  $ACR (and all images)"
echo "  also:      Event Grid namespace $NS (if it exists), environment $CAE, job migrate,"
echo "             identity $IDENTITY, logs $LAW"
# (az resource list can lag for new resources, so the list above is by name.)
if [ "${YES:-0}" != 1 ]; then
  printf 'Type the resource group name to confirm: '
  read -r answer
  [ "$answer" = "$RG" ] || { echo "Not deleted."; exit 1; }
fi
az group delete -n "$RG" --yes --no-wait
echo "Deleting $RG in the background (a few minutes). Check: az group show -n $RG"
