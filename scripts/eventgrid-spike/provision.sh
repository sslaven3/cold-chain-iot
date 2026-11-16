#!/usr/bin/env sh
# Creates a throwaway Event Grid namespace with the MQTT broker turned on,
# set up the way the cold-chain stack would use it:
#   - our CA uploaded; each client logs in with a cert whose CN = its name
#   - trucks may publish/subscribe only under wvicba/v1/trucks/<own id>/#
#   - cargo-ingest and truck-watch may subscribe to every truck topic
# Writes out/spike.env for spike_test.py. Delete everything with teardown.sh.
#
# Needs: Azure CLI 2.53.1+ (`az login` first) and make-certs.sh already run.
# Billing: the namespace is charged per hour while it exists. Run teardown.sh
# as soon as the test is done.
set -eu

# On Git Bash, `pwd -W` gives E:/... instead of /e/..., which Windows
# programs (python, az) can open even with path conversion turned off below.
HERE=$(cd "$(dirname "$0")" && { pwd -W 2>/dev/null || pwd; })
OUT="$HERE/out"
CERTS="$OUT/certs"
export MSYS_NO_PATHCONV=1

RG=${RG:-coldchain-egspike}
LOCATION=${LOCATION:-eastus}
# Namespace names become part of a public host name, so add a random suffix
# once and reuse it on reruns.
if [ -f "$OUT/spike.env" ]; then . "$OUT/spike.env"; fi
NS=${NS:-coldchain-eg-$(openssl rand -hex 3)}
# SubjectMatchesAuthenticationName (CA chain) or ThumbprintMatch (per-cert).
VALIDATION=${VALIDATION:-SubjectMatchesAuthenticationName}

[ -f "$CERTS/ca.crt" ] || { echo "Run make-certs.sh first." >&2; exit 1; }
az account show --query name -o tsv >/dev/null || { echo "Run 'az login' first." >&2; exit 1; }

echo "Resource group $RG, namespace $NS, region $LOCATION, validation $VALIDATION"
# Save the name now so a rerun after a failure reuses the same namespace.
printf 'RG=%s\nNS=%s\nLOCATION=%s\n' "$RG" "$NS" "$LOCATION" > "$OUT/spike.env"
az group create -n "$RG" -l "$LOCATION" -o none

az eventgrid namespace create -g "$RG" -n "$NS" -l "$LOCATION" \
  --topic-spaces-configuration "{state:Enabled}" -o none

# Ingest wants 2 sessions under one identity (two replicas) and long sessions.
# maximumSessionExpiryInHours is documented; the sessions-per-name key is
# the ARM property name and isn't in the CLI docs, so failure is only a warning.
az eventgrid namespace update -g "$RG" -n "$NS" \
  --topic-spaces-configuration "{maximumSessionExpiryInHours:8,maximumClientSessionsPerAuthenticationName:2}" -o none \
  || echo "WARN: couldn't set session limits; set them in the portal (Configuration) before running the test." >&2

if [ "$VALIDATION" = "SubjectMatchesAuthenticationName" ]; then
  # `az eventgrid namespace ca-certificate create --certificate <file>` gets a
  # 400 ("must be in valid PEM format") even for a plain PEM file, so call the
  # ARM API directly with the PEM text as encodedCertificate.
  python - "$CERTS/ca.crt" "$OUT/ca-cert.json" <<'EOF'
import json, sys
pem = open(sys.argv[1]).read().strip()
json.dump({"properties": {"description": "cold-chain spike CA", "encodedCertificate": pem}},
          open(sys.argv[2], "w"))
EOF
  NS_ID=$(az eventgrid namespace show -g "$RG" -n "$NS" --query id -o tsv)
  az rest --method put \
    --url "https://management.azure.com${NS_ID}/caCertificates/spike-ca?api-version=2025-02-15" \
    --body "@$OUT/ca-cert.json" -o none
fi

add_client() { # name role
  if [ "$VALIDATION" = "ThumbprintMatch" ]; then
    tp=$(openssl x509 -in "$CERTS/$1.crt" -noout -fingerprint -sha1 | cut -d= -f2 | tr -d :)
    auth="{validationScheme:ThumbprintMatch,allowed-thumbprints:[$tp]}"
  else
    auth="{validationScheme:SubjectMatchesAuthenticationName}"
  fi
  az eventgrid namespace client create -g "$RG" --namespace-name "$NS" -n "$1" \
    --authentication-name "$1" --attributes "{role:$2}" \
    --client-certificate-authentication "$auth" -o none
}
add_client TRK-01 truck
add_client TRK-02 truck
add_client cargo-ingest ingest
add_client truck-watch watch

az eventgrid namespace client-group create -g "$RG" --namespace-name "$NS" \
  -n trucks --group-query "attributes.role = 'truck'" -o none
az eventgrid namespace client-group create -g "$RG" --namespace-name "$NS" \
  -n readers --group-query "attributes.role IN ['ingest', 'watch']" -o none

# Same rules as infra/mosquitto/acl: %u becomes ${client.authenticationName}.
az eventgrid namespace topic-space create -g "$RG" --namespace-name "$NS" \
  -n truck-own --topic-templates 'wvicba/v1/trucks/${client.authenticationName}/#' -o none
az eventgrid namespace topic-space create -g "$RG" --namespace-name "$NS" \
  -n all-trucks --topic-templates 'wvicba/v1/trucks/+/#' -o none

bind() { # name group permission topic-space
  az eventgrid namespace permission-binding create -g "$RG" --namespace-name "$NS" \
    -n "$1" --client-group-name "$2" --permission "$3" --topic-space-name "$4" -o none
}
bind trucks-pub trucks Publisher truck-own
bind trucks-sub trucks Subscriber truck-own
bind readers-sub readers Subscriber all-trucks

HOST=$(az eventgrid namespace show -g "$RG" -n "$NS" \
  --query "topicSpacesConfiguration.hostname" -o tsv 2>/dev/null || true)
if [ -z "$HOST" ]; then
  echo "WARN: couldn't read the MQTT host name. Copy it from the portal (namespace Overview) into out/spike.env as HOST=..." >&2
fi

cat > "$OUT/spike.env" <<EOF
RG=$RG
NS=$NS
LOCATION=$LOCATION
HOST=$HOST
EOF
echo "Done. Wrote $OUT/spike.env (HOST=$HOST)."
echo "Permission changes can take a couple of minutes to apply; then run spike_test.py."
