#!/usr/bin/env sh
# Real network cut for demos: disconnects the truck simulator from field_net,
# so every truck loses its broker connection at once.
#   scripts/outage.sh cut       # trucks go offline (LWT fires after keepalive)
#   scripts/outage.sh restore   # trucks reconnect and replay their buffers
# Per-truck outages for experiments use the simulator's modem toggle instead.
set -eu

NET=cold-chain_field_net
CTR=$(docker compose ps -q truck-sim)
[ -n "$CTR" ] || { echo "truck-sim is not running" >&2; exit 1; }

case "${1:-}" in
  cut)     docker network disconnect "$NET" "$CTR" && echo "field_net cut" ;;
  restore) docker network connect "$NET" "$CTR" && echo "field_net restored" ;;
  *)       echo "usage: $0 cut|restore" >&2; exit 2 ;;
esac
