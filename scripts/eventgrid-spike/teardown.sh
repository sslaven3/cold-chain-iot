#!/usr/bin/env sh
# Deletes the spike's resource group (namespace and everything in it).
# Certificates in out/certs are kept so a rerun can reuse them.
set -eu

HERE=$(cd "$(dirname "$0")" && pwd)
if [ -f "$HERE/out/spike.env" ]; then . "$HERE/out/spike.env"; fi
RG=${RG:-coldchain-egspike}

echo "Deleting resource group $RG (runs in the background on Azure's side)..."
az group delete -n "$RG" --yes --no-wait
rm -f "$HERE/out/spike.env" "$HERE/out/ca-cert.json"
echo "Check it's gone with: az group exists -n $RG"
