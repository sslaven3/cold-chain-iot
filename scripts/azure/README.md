# Azure cloud edition

Scripts that build and run the stack on Azure next to the IONOS VPS
([docs/azure-deployment-plan.md](../../docs/azure-deployment-plan.md)). The VPS stays the
primary stack and the one the evaluation runs on; Azure shows the same system on managed
services.

| VPS (Compose) | Azure |
|---|---|
| Mosquitto, TLS listener 8883 | Event Grid MQTT namespace, certificate logins, per-truck access rules |
| TimescaleDB container | PostgreSQL Flexible Server B1ms, PostgreSQL 16, TimescaleDB and btree_gist |
| Caddy (HTTPS, routes `/api` and `/hubs`) | The dashboard app's HTTPS ingress; its nginx forwards `/api` and `/hubs` to `cargo-api` |
| `docker compose build` | Built with the local Docker, pushed to Azure Container Registry |
| `migrate` service | `migrate` Container Apps job (migrations and the dev seed) |
| truck-sim, cargo-ingest, cargo-processor, cargo-api, web | One Container App each |

Everything is in one resource group, `coldchain-azure`. The registry, pull identity, and
logs are in East US (`LOCATION`); the database, Event Grid namespace, and Container Apps
are in Central US (`REGION`), because this account can't create PostgreSQL Flexible
Server in East US.

## Use

Needs the Azure CLI (`az login` first), Docker Desktop (running), `openssl`, and Python. Run from Git Bash.

```sh
sh scripts/azure/up.sh        # create everything (15-20 min the first time); prints the dashboard URL
sh scripts/azure/stop.sh      # after every session: apps stopped, database stopped, Event Grid deleted
sh scripts/azure/start.sh     # before a session or demo (about 7 min)
sh scripts/azure/teardown.sh  # end of the course: delete the resource group (asks to confirm)
```

- `up.sh` is safe to re-run. It reuses what exists and rebuilds the images (`SKIP_BUILD=1`
  reuses the last build). Run it again after code changes to deploy them.
- `make-certs.sh` (run by `up.sh`) makes an **Azure-only** CA and a certificate per
  identity: TRK-01 to TRK-12, cargo-ingest, and truck-watch. The VPS's CA key never leaves
  the VPS.
- `build.sh` builds the six images with the local Docker and pushes them to the registry.
  Free-account subscriptions can't run ACR Tasks (`az acr build` fails with
  `TasksOperationsNotAllowed`). `az acr login` gives Docker a short-lived Azure token, so
  no registry password is involved. The repo's Dockerfiles and the VPS build are unchanged;
  only the web image gets the Azure nginx config, from a staged copy in `out/build/`.
- `up.sh` registers the resource providers it needs the first time (a new subscription
  isn't registered for Container Registry or Managed Identity).

`scripts/azure/out/` (gitignored) holds the state: generated names, the database
password, the API write key (`API_WRITE_KEY`, for the dashboard's New shipment page), and
the certificates. Never commit or paste it. Keep it after `teardown.sh` to reuse the same
names and CA.

## Costs

| | Running | Stopped (`stop.sh`) |
|---|---|---|
| 5 apps, 0.25 vCPU / 0.5 GB each | about $0.14/h | $0 (revisions deactivated) |
| PostgreSQL B1ms, 32 GB | about $0.02/h | storage, about $4/month |
| Event Grid namespace | about $0.04/h | $0 (deleted) |
| Container Registry Basic | about $0.17/day | about $0.17/day |
| Log Analytics | capped at 0.1 GB/day | about $0 |

About **$0.20 an hour** while running. Azure restarts a stopped database on its own after
7 days, so run `teardown.sh` before a longer break. The free account's $200 credit runs out
around Dec 13.

## Differences from the VPS

- **One ingest replica.** Ingest keeps a fixed MQTT client id so the broker holds its
  persistent session across restarts. Two replicas would need two stable ids, and Container
  Apps replicas don't have stable names. Event Grid sessions last at most 8 hours
  (`Mqtt__SessionExpirySeconds=28800`).
- **Ingest keeps the `$share` subscription** (the code's default). The VPS uses a plain one
  because Mosquitto 2.0 drops `$share` subscriptions on restart.
- **Trust.** Event Grid's server certificate is public, so ingest (`Mqtt__CaFile` empty) and
  the simulator (no `ca.crt` in its folder) check it against the system's trusted roots.
  Client certificates still come from our CA.
- **Certificates as secrets.** Each app's MQTT certificate and key are Container Apps secrets
  mounted as files in `/mnt/mqtt-certs`. Secret files have lower-case names, which the
  simulator accepts.
- **The API is internal.** Only the dashboard has public ingress; its nginx
  (`scripts/azure/nginx.conf`) forwards `/api`, `/swagger`, and `/hubs` (WebSockets) to
  `cargo-api`.

## Troubleshooting

```sh
az containerapp logs show -g coldchain-azure -n cargo-ingest --tail 50
az containerapp job execution list -g coldchain-azure -n migrate -o table
az containerapp revision list -g coldchain-azure -n web -o table
```
