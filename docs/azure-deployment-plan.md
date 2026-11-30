# Azure Deployment Plan: Cold-Chain Monitor

SENG650 Cold-Chain Shipment Monitor · Sean · Last updated 2026-11-30
Shared copy for comments: [Azure Deployment Plan (Claude doc)](https://claude.ai/artifact/CUhMTa3yjMYzQrDLsXQQmA)

## Summary

We'll add an Azure "cloud edition" of the stack next to the IONOS VPS: Azure Container Apps for the .NET services and the dashboard, Azure Database for PostgreSQL Flexible Server for TimescaleDB, and Azure Event Grid's MQTT broker with certificate logins. Everything lives in one Azure resource group on one bill. It should cost a few dollars a month if we take it down when we're not using it, and about $75–95 a month if it runs around the clock.

- **Event Grid replaces EMQX.** We first picked EMQX Cloud Serverless because it kept password logins. A spike on 2026-11-15 showed Event Grid handles everything we rely on (retained status, a retained Last Will, persistent sessions, shared subscriptions, and per-truck access rules), so we're switching to certificates instead of using an outside broker. See [Broker choice](#broker-choice).
- **The VPS stays the primary stack.** Architecture doc §2 chose one server so detection-delay measurements share one clock, so the Mode A/B measurements (G4) still run there.
- **The Azure version is for the report and demos.** It shows managed services (PaaS) with no schema changes.
- **No Azure for Students credit.** Sean's account is a free account with $200 of credit until about Dec 13, then pay-as-you-go. We keep costs down by taking resources down when idle and deleting them at the end.
- **Built and running on 2026-11-30.** `scripts/azure/` creates, starts, stops, and deletes the stack ([README](../scripts/azure/README.md)). The full path works: 12 simulated trucks log in to Event Grid with their certificates, ingest stores their readings in PostgreSQL, and the dashboard serves them over HTTPS with live updates. See [As built](#as-built-2026-11-30) for where it differs from this plan.

## Architecture

Trucks reach Azure only through the Event Grid MQTT broker.

```
                           ┌─────────────────────── Azure resource group ───────────────────────┐
┌─────────────────────┐    │ ┌──────────────────┐   ┌──────────────────┐                        │
│ Truck simulator ×12 │───▶│ │ Event Grid MQTT  │──▶│ Cargo.Ingest ×2  │──▶┌──────────────────┐ │
│ laptop or VPS       │    │ │ namespace, certs │   │ Container App    │   │ PostgreSQL       │ │
└─────────────────────┘    │ │ TLS 8883         │   └──────────────────┘   │ Flexible Server  │ │
                           │ └──────────────────┘   ┌──────────────────┐   │ TimescaleDB      │ │
                           │                        │ Cargo.Processor  │◀─▶│                  │ │
                           │                        │ Container App    │   │                  │ │
                           │                        └──────────────────┘   │                  │ │
                           │                        ┌──────────────────┐   │                  │ │
                           │                        │ Cargo.Api        │──▶│                  │ │
                           │                        │ Container App    │   │                  │ │
                           │                        └─────────▲────────┘   │                  │ │
                           │                                  │            └──────────────────┘ │
                           │                        ┌─────────┴────────┐                        │
┌─────────────────────┐    │                        │ Dashboard (web)  │                        │
│ Browser (HTTPS)     │───▶│                        │ Container App,   │                        │
└─────────────────────┘    │                        │ HTTPS ingress    │                        │
                           │                        └──────────────────┘                        │
                           └────────────────────────────────────────────────────────────────────┘
```

The services and their wiring are the same as on the VPS. Mosquitto becomes an Event Grid namespace, Postgres becomes a managed server, and Caddy is replaced by Container Apps' built-in HTTPS ingress. Ingest runs two replicas that share one certificate and a `$share` subscription. Only the dashboard (and the API, if the browser calls it directly) is public; ingest and the processor have no ingress.

## Broker choice

Azure Event Grid's MQTT broker, with X.509 certificate logins. We compared the options on 2026-11-12 and tested Event Grid on 2026-11-15.

| Option | Verdict | Why |
| --- | --- | --- |
| [Azure Event Grid MQTT](https://learn.microsoft.com/en-us/azure/event-grid/mqtt-support) | **Use** | Passed every check in the spike (below). Same subscription, region, and bill as the rest of the stack. Logins are certificates, Entra ID, OAuth, or a custom webhook, with no built-in passwords, so we move to certificates. About $30 a month while the namespace exists, and it can't be stopped. |
| [EMQX Cloud Serverless](https://docs.emqx.com/en/cloud/latest/price/plans.html) | Fallback | Free tier with password logins, retained messages, Last Will, and shared subscriptions. Runs on AWS or Google Cloud, not Azure, limits each client to 10 publishes a second, and stops after 30 days with no connections. |
| [HiveMQ Cloud Serverless](https://docs.hivemq.com/hivemq-cloud/serverless-end-of-life.html) | Not available | No new clusters can be created, and it shuts down on 2026-12-31. |
| Azure IoT Hub | No | Only fixed topic names (`devices/{id}/...`), so our `wvicba/v1/...` topics won't work. |

### Spike results

`scripts/eventgrid-spike/` created a namespace set up the way our stack would use it: our own CA, a client per identity whose certificate CN is its name, and topic spaces copied from `infra/mosquitto/acl`. Run on 2026-11-15 in East US.

| Test | Result | What it means for us |
| --- | --- | --- |
| T1: retained message to a new wildcard subscriber | Pass | The watcher and dashboard get each truck's last status when they subscribe to `wvicba/v1/trucks/+/status`. The docs didn't say this works. |
| T2: Last Will sent with `retain=True` | Pass | A crashed truck shows `offline`, delivered live and kept as the retained status. This was the biggest unknown. |
| T3: messages queued for an offline persistent session | 150 of 150 delivered; the session survived | Better than the documented limit of 100 messages or 1 MB. We don't rely on it, because it isn't documented. |
| T4: session expiry when asking for 24 hours | 8 hours granted | Matches the docs. Ingest must reconnect within 8 hours or its queued messages are lost. |
| T5: two sessions under one identity sharing `$share` | Pass; 20 messages split 11 and 9 | Two ingest replicas can share one certificate, so one keeps receiving while the other restarts. |
| T6: a truck publishing to another truck's topic | Denied (PUBACK reason 135); the connection stays open | Per-truck rules work the same as Mosquitto's `%u` ACL. |

Event Grid limits that matter to us:

- **TLS only**, on port 8883 (or MQTT over WebSockets on 443). There's no plain port 1883.
- **Sessions expire after at most 8 hours.** An ingest outage longer than that loses readings, so we run two replicas and alert when ingest is down.
- **Queued messages per session:** documented as 100 or 1 MB (150 worked in the spike). With two replicas sharing the subscription, one restarting replica doesn't build a queue.
- **At most 2 sessions per client name** in our setup (`maximumClientSessionsPerAuthenticationName`), which the provision script sets for the two ingest replicas.
- **Every client is registered** in the namespace, each with a certificate whose CN is its name: TRK-01 to TRK-12, cargo-ingest, and truck-watch, 14 in all.
- **Provisioning quirk:** `az eventgrid namespace ca-certificate create` rejects a valid PEM file with a 400 error, so the scripts upload the CA through the ARM API (`az rest`) instead.

## Code and config changes

Four changes, and the schema needs none: our only TimescaleDB feature is `create_hypertable` (V001), which the Azure build supports.

1. **Certificates instead of passwords, on both brokers (done for the VPS stack).** `scripts/make-mqtt-certs.sh` makes a project CA and one client certificate per identity, with CN set to the identity (`TRK-01`, `cargo-ingest`, and so on). When `MQTT_TLS_DIR` is set, the simulator (`login()` in `sim/src/truck_sim/uplink.py`) calls `tls_set` with its truck's certificate and sends its ID as the username; `truck-watch --tls-dir` does the same. Ingest loads its certificate through MQTTnet's TLS options when `Mqtt__CertFile` is set (`Cargo.Ingest/MqttTls.cs`). With `Mqtt__CaFile` empty it trusts the system store, which is what Event Grid's public server certificate needs. On the VPS, Mosquitto's TLS listener 8883 has `require_certificate true` and `use_identity_as_username true`, so `infra/mosquitto/acl` doesn't change and one code path works with both brokers. For Azure, upload `infra/mosquitto/certs/ca/ca.crt` as the namespace CA and register each client with its CN as the authentication name. The CA's private key stays out of the repo.
2. **Ingest session expiry.** `Options.cs` sets `SessionExpirySeconds` to 86,400 (24 hours). Make it a setting per environment and use 28,800 (8 hours) on Azure, which is the most Event Grid grants.
3. **Two ingest replicas.** Set Cargo.Ingest's Container App to a minimum and maximum of 2 replicas. Both connect as `cargo-ingest` and share `$share/ingest/wvicba/v1/trucks/+/#`, which the spike confirmed.
4. **Broker access rules in Event Grid.** Client groups `trucks` and `readers` (selected by a `role` attribute), topic spaces `truck-own` (`wvicba/v1/trucks/${client.authenticationName}/#`) and `all-trucks` (`wvicba/v1/trucks/+/#`), and Publisher/Subscriber bindings. This is the same setup as the spike's `provision.sh`, so the `up` script reuses it.

Connection details and certificate paths come from environment variables, so the Compose setup on the VPS changes only in the Mosquitto config and the certificate mounts.

## Costs and saving money

Taking things down saves almost all of the cost. The Event Grid namespace can't be stopped, so day to day we delete and recreate it, which takes a couple of minutes because the certificates are reused. Running costs are about $0.11 an hour for the four apps (0.25 vCPU and 0.5 GB each), about $0.02 an hour for the database, and about $0.04 an hour for the Event Grid namespace. The Container Apps free grant covers roughly the first 50 app-hours each month. These are approximate US list prices; confirm them in the Azure pricing calculator.

| Resource | How to turn it off | Charged while off |
| --- | --- | --- |
| Container Apps (Consumption plan) | Scale each app to 0 replicas | Nothing; a Consumption-only environment has no base charge |
| PostgreSQL Flexible Server (B1ms) | `az postgres flexible-server stop` | Storage and backups, about $4 a month for 32 GB. **Azure restarts it on its own after 7 days.** |
| Event Grid namespace | Can't be stopped; delete it and recreate it | Nothing once deleted. About $30 a month while it exists, plus $1 per million MQTT operations after the first million each month. |
| Images | Pull from GitHub Container Registry (GHCR) instead of Azure Container Registry | $0. Azure Container Registry Basic would cost about $5 a month and can't be stopped. |
| Log Analytics | Nothing to stop; set a daily cap | Billed per GB ingested, so about $0 when idle |

- **Day to day:** stop the apps and the database, and delete the namespace. Expect a few dollars a month, mostly database storage.
- **Breaks longer than a week, and the end of the semester:** delete the resource group, so the database doesn't restart itself and run up charges.
- **Free credit:** the $200 credit runs out around Dec 13, which covers the Dec 2 presentation and the Dec 9 report.

## Scripting plan

Four scripts using the Azure CLI (`az`), with everything in one resource group so teardown is a single command.

| Script | What it does | When we run it |
| --- | --- | --- |
| `up` | Creates the resource group, Log Analytics workspace with a daily cap, Container Apps environment, PostgreSQL server (TimescaleDB allowed and preloaded), the Event Grid namespace with our CA, clients, and access rules, and the four apps pulling images from GHCR. Then runs the migrate step once. Takes about 10–15 minutes, mostly the database. | Once, and again after a teardown |
| `start` | Recreates the Event Grid namespace with the same name (so the host name doesn't change), starts the database and waits until it's ready, then scales the apps up (ingest to 2) | Before a work session or demo |
| `stop` | Scales the apps to 0, stops the database, and deletes the namespace | After every session |
| `teardown` | `az group delete` on the resource group | End of semester, or before a break longer than a week |

The Event Grid steps come from `scripts/eventgrid-spike/provision.sh`. A new GitHub Actions workflow will build the images and push them to GHCR.

## As built (2026-11-30)

The stack matches the architecture above, with these differences, each forced by what the
free account or the tools allow:

| Plan | As built | Why |
|---|---|---|
| Images in GHCR, built by a GitHub Actions workflow | **Azure Container Registry Basic** (about $0.17/day), images built with the **local Docker** and pushed (`build.sh`) | The repo is private, so GHCR images are private and Azure would need a GitHub token. ACR Tasks (`az acr build`) are blocked for free-account subscriptions (`TasksOperationsNotAllowed`); `az acr login` gives Docker a short-lived Azure token, so no password is handled. |
| Everything in East US | Registry, identity, and logs in East US; **database, Event Grid, and apps in Central US** | This account can't create PostgreSQL Flexible Server in East US, East US 2, South Central US, West US 2, or Canada East ("location is restricted"). The database, broker, and apps stay together for low latency. |
| Two ingest replicas sharing `$share` | **One ingest replica** | Ingest keeps a fixed MQTT client id so the broker holds its persistent session across restarts. Two replicas would need two stable ids, and Container Apps replicas don't have stable names. |
| The browser calls the API | **Only the dashboard is public**; its nginx (`scripts/azure/nginx.conf`) forwards `/api`, `/swagger`, and `/hubs` to the internal `cargo-api` | One HTTPS origin, as with Caddy on the VPS. The proxy must use HTTP/1.1: Container Apps' internal ingress answers HTTP/1.0 with 426. |
| — | The **simulator runs as a fifth Container App** | The whole cloud edition starts and stops together (Sean's choice). |
| `az containerapp create --yaml` | Apps are deployed with a **direct ARM `PUT`** (`az rest`) | Azure CLI 2.92 rejects the same definition through `--yaml` ("could not be converted to System.Boolean"). |

Code changes: the simulator now trusts the system's root certificates when its certificate
folder has no `ca.crt` (Event Grid's server certificate is public), and it accepts
lower-case certificate file names (Container Apps mounts secrets as files named after
lower-case secret names). Neither changes the VPS, which has `ca.crt`.

Measured: `up.sh` about 15 to 20 minutes from nothing (most of it the database and the
first image push); `stop.sh` about 4 minutes; `start.sh` about 7 minutes. After `start.sh`
readings arrive within about a minute. Running costs about $0.20 an hour; stopped, about
$0.30 a day (database storage and the registry).

## Open questions and next steps

- [x] ~~Does Azure PostgreSQL Flexible Server offer TimescaleDB on PostgreSQL 16?~~ Yes. `timescaledb` and `btree_gist` are allow-listed and TimescaleDB is preloaded (`up.sh`); all migrations (V001 to V011) and the dev seed run unchanged.
- [x] ~~Can a deleted namespace be recreated right away with the same name?~~ Yes, with the same host name (tested with `stop.sh` then `start.sh`), so the apps need no changes.
- [x] ~~Where does the CA private key live?~~ Azure has its own CA (`scripts/azure/make-certs.sh`), kept in `scripts/azure/out/certs/` (gitignored) on the machine that runs the scripts. The VPS's CA key never leaves the VPS. Rerunning `make-certs.sh` issues certificates for new identities.
- [x] ~~How do the simulator and ingest get their certificates in Azure?~~ As Container Apps secrets mounted as files in `/mnt/mqtt-certs` (`scripts/azure/apps.py`).
- [x] ~~Does Event Grid keep a retained Last Will and deliver retained messages to wildcard subscribers?~~ Yes (spike T1 and T2).
- [x] ~~Can two ingest replicas share one identity?~~ Yes (spike T5).
- [x] ~~Switch the simulator, ingest, and Mosquitto to certificates (replaces the Nov 25 TLS item).~~ Done; see change 1.
- [x] ~~Write the `up`, `start`, `stop`, and `teardown` scripts.~~ Done (`scripts/azure/`). No GHCR workflow: images go to ACR (see As built).
- [ ] Delete the resource group with `teardown.sh` after the Dec 9 recording, before the credit ends (about Dec 13).

## Sources

- [Event Grid MQTT support](https://learn.microsoft.com/en-us/azure/event-grid/mqtt-support), [Event Grid retained messages](https://learn.microsoft.com/en-us/azure/event-grid/mqtt-retain), [Event Grid client authentication](https://learn.microsoft.com/en-us/azure/event-grid/mqtt-client-authentication), [az eventgrid namespace ca-certificate](https://learn.microsoft.com/en-us/cli/azure/eventgrid/namespace/ca-certificate)
- [EMQX Cloud plans and limits](https://docs.emqx.com/en/cloud/latest/price/plans.html), [EMQX Serverless restrictions](https://docs.emqx.com/en/cloud/latest/create/restriction.html)
- [HiveMQ Serverless end of life](https://docs.hivemq.com/hivemq-cloud/serverless-end-of-life.html)
- [Azure Container Apps billing](https://learn.microsoft.com/azure/container-apps/billing)
