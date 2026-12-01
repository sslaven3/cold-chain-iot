#!/usr/bin/env sh
# Creates the whole Azure stack in one resource group (docs/azure-deployment-plan.md):
#   Log Analytics (daily cap), Container Registry + images, a pull identity,
#   PostgreSQL Flexible Server (TimescaleDB, btree_gist), Event Grid MQTT (our CA, a
#   client per identity, per-truck access rules), a Container Apps environment, the
#   migrate job (migrations + dev seed), and five apps: cargo-api, cargo-processor,
#   cargo-ingest, web (public HTTPS), and truck-sim (12 trucks).
#
# Safe to re-run: each step reuses what exists. Takes about 15 to 20 minutes the first
# time, mostly the database and the image builds. SKIP_BUILD=1 reuses the images.
# Costs about $0.20 an hour while running. Afterwards: stop.sh (daily) or teardown.sh.
set -eu
. "$(dirname "$0")/lib.sh"
require_login
save_state

say "Resource providers"
# A new subscription has to opt in to each service once. Registering is free.
for ns in Microsoft.App Microsoft.ContainerRegistry Microsoft.ManagedIdentity Microsoft.EventGrid \
          Microsoft.DBforPostgreSQL Microsoft.OperationalInsights; do
  if [ "$(az provider show -n "$ns" --query registrationState -o tsv)" != Registered ]; then
    echo "Registering $ns"
    az provider register -n "$ns" --wait -o none
  fi
done

say "Resource group $RG in $LOCATION (suffix $SUFFIX)"
[ -f "$CERTS/ca.crt" ] && [ -f "$CERTS/cargo-ingest.crt" ] || sh "$AZ_DIR/make-certs.sh"
az group create -n "$RG" -l "$LOCATION" -o none

say "Log Analytics workspace $LAW (0.1 GB/day cap)"
az monitor log-analytics workspace create -g "$RG" -n "$LAW" -l "$LOCATION" -o none
az monitor log-analytics workspace update -g "$RG" -n "$LAW" --quota 0.1 -o none
LAW_ID=$(az monitor log-analytics workspace show -g "$RG" -n "$LAW" --query customerId -o tsv)
LAW_KEY=$(az monitor log-analytics workspace get-shared-keys -g "$RG" -n "$LAW" --query primarySharedKey -o tsv)

say "Container Registry $ACR and pull identity $IDENTITY"
az acr show -n "$ACR" -o none 2>/dev/null || az acr create -g "$RG" -n "$ACR" --sku Basic -l "$LOCATION" -o none
ACR_ID=$(az acr show -n "$ACR" --query id -o tsv)
az identity show -g "$RG" -n "$IDENTITY" -o none 2>/dev/null || az identity create -g "$RG" -n "$IDENTITY" -l "$LOCATION" -o none
IDENTITY_ID=$(az identity show -g "$RG" -n "$IDENTITY" --query id -o tsv)
PRINCIPAL=$(az identity show -g "$RG" -n "$IDENTITY" --query principalId -o tsv)
# A new identity takes a minute or so to appear in Entra ID, so retry the assignment.
if [ -z "$(az role assignment list --scope "$ACR_ID" --role AcrPull \
            --query "[?principalId=='$PRINCIPAL'].id | [0]" -o tsv)" ]; then
  tries=0
  until az role assignment create --assignee-object-id "$PRINCIPAL" \
          --assignee-principal-type ServicePrincipal --role AcrPull --scope "$ACR_ID" -o none 2>/dev/null; do
    tries=$((tries + 1))
    [ "$tries" -lt 12 ] || { echo "Couldn't give $IDENTITY AcrPull on $ACR." >&2; exit 1; }
    sleep 10
  done
  echo "Gave $IDENTITY AcrPull on $ACR."
fi

if [ "${SKIP_BUILD:-0}" != 1 ] || [ -z "$BUILT_TAG" ]; then
  sh "$AZ_DIR/build.sh"
  . "$STATE"   # picks up BUILT_TAG
fi
TAG=$BUILT_TAG
echo "Images: tag $TAG"

say "PostgreSQL Flexible Server $PG (B1ms, PostgreSQL 16, $REGION)"
if ! az postgres flexible-server show -g "$RG" -n "$PG" -o none 2>/dev/null; then
  # 0.0.0.0 = allow connections from Azure services (the Container Apps), nothing else.
  az postgres flexible-server create -g "$RG" -n "$PG" -l "$REGION" \
    --tier Burstable --sku-name Standard_B1ms --storage-size 32 --version 16 \
    --admin-user "$PG_ADMIN" --admin-password "$PG_PASSWORD" \
    --public-access 0.0.0.0 --yes -o none
fi
allowed=$(az postgres flexible-server parameter show -g "$RG" -s "$PG" -n azure.extensions --query allowedValues -o tsv | tr "[:lower:]" "[:upper:]")
case ",$allowed," in
  *,TIMESCALEDB,*) ;;
  *) echo "TimescaleDB isn't offered for this server (allowed: $allowed)." >&2; exit 1 ;;
esac
az postgres flexible-server parameter set -g "$RG" -s "$PG" -n azure.extensions \
  --value TIMESCALEDB,BTREE_GIST -o none
preload=$(az postgres flexible-server parameter show -g "$RG" -s "$PG" -n shared_preload_libraries --query value -o tsv)
case ",$preload," in
  *,timescaledb,*) ;;
  *)
    az postgres flexible-server parameter set -g "$RG" -s "$PG" -n shared_preload_libraries \
      --value "${preload:+$preload,}timescaledb" -o none
    echo "Restarting the database to load TimescaleDB."
    az postgres flexible-server restart -g "$RG" -n "$PG" -o none
    ;;
esac
az postgres flexible-server db show -g "$RG" -s "$PG" -n "$PG_DB" -o none 2>/dev/null \
  || az postgres flexible-server db create -g "$RG" -s "$PG" -n "$PG_DB" -o none
PG_HOST=$(az postgres flexible-server show -g "$RG" -n "$PG" --query fullyQualifiedDomainName -o tsv)

say "Event Grid MQTT namespace $NS"
eventgrid_up
EG_HOST=$(eg_host)

say "Container Apps environment $CAE"
az containerapp env show -g "$RG" -n "$CAE" -o none 2>/dev/null \
  || az containerapp env create -g "$RG" -n "$CAE" -l "$REGION" \
       --logs-workspace-id "$LAW_ID" --logs-workspace-key "$LAW_KEY" -o none
CAE_ID=$(az containerapp env show -g "$RG" -n "$CAE" --query id -o tsv)

say "Migrations and dev seed (job: migrate)"
if az containerapp job show -g "$RG" -n migrate -o none 2>/dev/null; then
  az containerapp job update -g "$RG" -n migrate --image "$ACR.azurecr.io/migrate:$TAG" -o none
else
  az containerapp job create -g "$RG" -n migrate --environment "$CAE" \
    --trigger-type Manual --replica-timeout 1800 --replica-retry-limit 0 --parallelism 1 \
    --image "$ACR.azurecr.io/migrate:$TAG" --cpu 0.25 --memory 0.5Gi \
    --mi-user-assigned "$IDENTITY_ID" --registry-server "$ACR.azurecr.io" --registry-identity "$IDENTITY_ID" \
    --secrets "pgpw=$PG_PASSWORD" \
    --env-vars "PGHOST=$PG_HOST" "PGSSLMODE=require" "POSTGRES_USER=$PG_ADMIN" \
               "POSTGRES_DB=$PG_DB" "POSTGRES_PASSWORD=secretref:pgpw" "SEED_DEV_DATA=true" -o none
fi
run_job migrate

say "Apps"
export OUT CERTS ACR TAG NUM_TRUCKS REGION PG_HOST PG_DB PG_ADMIN PG_PASSWORD API_WRITE_KEY \
       IDENTITY_ID CAE_ID EG_HOST
python "$AZ_DIR/apps.py" >/dev/null
# cargo-api first: the dashboard's nginx resolves it when it starts.
# A PUT of the full resource creates or updates it. (`az containerapp create --yaml` with
# the same content fails in Azure CLI 2.92, so the scripts call the API directly.)
SUB=$(az account show --query id -o tsv)
for name in cargo-api cargo-processor cargo-ingest web truck-sim; do
  echo "Deploying $name"
  url="https://management.azure.com/subscriptions/$SUB/resourceGroups/$RG/providers/Microsoft.App/containerApps/$name?api-version=2025-07-01"
  az rest --method put --url "$url" --body "@$OUT/apps/$name.json" -o none
  wait_app "$name"
  # After stop.sh, an unchanged definition (SKIP_BUILD=1) keeps the stopped revision.
  rev=$(latest_revision "$name")
  [ "$(revision_active "$name" "$rev")" = true ]     || az containerapp revision activate -g "$RG" -n "$name" --revision "$rev" -o none
done
rm -rf "$OUT/apps"   # the definitions hold secrets; Azure has them now

URL=$(az containerapp show -g "$RG" -n web --query properties.configuration.ingress.fqdn -o tsv)
say "Done"
echo "Dashboard:      https://$URL"
echo "MQTT broker:    $EG_HOST:8883"
echo "Database:       $PG_HOST"
echo "API write key:  API_WRITE_KEY in $STATE"
echo "Running costs about \$0.20 an hour. When you're done: sh scripts/azure/stop.sh"
