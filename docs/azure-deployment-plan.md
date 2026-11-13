# Azure Deployment Plan: Cold-Chain Monitor

SENG650 Cold-Chain Shipment Monitor · Sean · Last updated 2026-11-12
Shared copy for comments: [Azure Deployment Plan (Claude doc)](https://claude.ai/artifact/CUhMTa3yjMYzQrDLsXQQmA)

## Summary

We'll add an Azure "cloud edition" of the stack next to the IONOS VPS: Azure Container Apps for the .NET services and the dashboard, Azure Database for PostgreSQL Flexible Server for TimescaleDB, and EMQX Cloud Serverless as the MQTT broker. It should cost a few dollars a month if we stop it when we're not using it, and about $45–65 a month if it runs around the clock.

- **The VPS stays the primary stack.** Architecture doc §2 chose one server so detection-delay measurements share one clock, so the Mode A/B measurements (G4) still run there.
- **The Azure version is for the report and demos.** It shows managed services (PaaS) with almost no schema changes.
- **No Azure for Students credit.** Sean isn't a full-time student, so we keep costs down by stopping resources when idle and deleting them at the end.
- **Nothing is built yet.** The next step is scripts to create, start, stop, and delete the resources.

## Architecture

Trucks reach Azure only through the EMQX broker.

```
                                                     ┌──────────── Azure resource group ───────────┐
┌─────────────────────┐   ┌──────────────────────┐   │ ┌──────────────────┐                        │
│ Truck simulator ×12 │──▶│ EMQX Serverless      │──▶│ │ Cargo.Ingest     │──▶┌──────────────────┐ │
│ laptop or VPS       │   │ AWS, MQTT/TLS 8883   │   │ │ Container App    │   │ PostgreSQL       │ │
└─────────────────────┘   └──────────────────────┘   │ └──────────────────┘   │ Flexible Server  │ │
                                                     │ ┌──────────────────┐   │ TimescaleDB      │ │
                                                     │ │ Cargo.Processor  │◀─▶│                  │ │
                                                     │ │ Container App    │   │                  │ │
                                                     │ └──────────────────┘   │                  │ │
                                                     │ ┌──────────────────┐   │                  │ │
                                                     │ │ Cargo.Api        │──▶│                  │ │
                                                     │ │ Container App    │   └──────────────────┘ │
                                                     │ └─────────▲────────┘                        │
                                                     │           │                                 │
                                                     │ ┌─────────┴────────┐                        │
                          ┌──────────────────────┐   │ │ Dashboard (web)  │                        │
                          │ Browser (HTTPS)      │──▶│ │ Container App,   │                        │
                          └──────────────────────┘   │ │ HTTPS ingress    │                        │
                                                     │ └──────────────────┘                        │
                                                     └─────────────────────────────────────────────┘
```

The services and their wiring are the same as on the VPS. Mosquitto becomes EMQX, Postgres becomes a managed server, and Caddy is replaced by Container Apps' built-in HTTPS ingress. Only the dashboard (and the API, if the browser calls it directly) is public; ingest and the processor have no ingress.

## Broker choice

EMQX Cloud Serverless is the broker, because it's the only free hosted option that keeps password logins, retained messages, and Last Will. We checked the options on 2026-11-12.

| Option | Verdict | Why |
| --- | --- | --- |
| [EMQX Cloud Serverless](https://docs.emqx.com/en/cloud/latest/price/plans.html) | **Use** | Free: 1 GB of traffic, 1M session-minutes, and 1M rule actions a month. Username/password, per-user access rules, retained messages, Last Will, QoS 1, and shared subscriptions. Runs on AWS or Google Cloud, not Azure. |
| [HiveMQ Cloud Serverless](https://docs.hivemq.com/hivemq-cloud/serverless-end-of-life.html) | Not available | No new clusters can be created, and it shuts down on 2026-12-31. HiveMQ Starter costs about $0.34 an hour and needs a card. |
| [Azure Event Grid MQTT](https://learn.microsoft.com/en-us/azure/event-grid/mqtt-support) | Stretch goal | No built-in password login (certificates, Entra ID, OAuth, or a custom webhook). The session queue holds 100 messages, about 80 s of ingest downtime. The docs don't say whether a retained Last Will or retained delivery to wildcard subscriptions works. About $30 a month while it exists. |
| Azure IoT Hub | No | Only fixed topic names (`devices/{id}/...`), so our `wvicba/v1/...` topics won't work. |

EMQX free-tier limits that matter to us:

- **TLS only**, on port 8883, and the client must send the server name (SNI). There's no plain port 1883.
- **10 publishes a second per client.** Normal 10-second readings are far below this, but the simulator's backlog drain after an outage would be slowed.
- **Up to 1,000 queued messages** for an offline persistent session. MQTT 3.x sessions expire after 2 hours; the docs don't give the MQTT 5 limit.
- **The spend limit defaults to $0**, so the broker stops when the free amounts run out. Traffic runs out first, at about 5 MB per running hour (roughly 200 hours a month). After that it's $0.15 per GB.
- **Stopped after 30 days** with no connections, and it can be deleted 30 days after that.

## Code and config changes

Four changes, and the schema needs none: our only TimescaleDB feature is `create_hypertable` (V001), which the Azure build supports.

1. **TLS to the broker.** The simulator (`sim/src/truck_sim/uplink.py`, paho `tls_set`) and ingest (`Cargo.Ingest`, MQTTnet TLS options) connect to EMQX on port 8883 with SNI. This was already planned for the Nov 25 hardening.
2. **Ingest session expiry.** `Options.cs` sets `SessionExpirySeconds` to 86,400 (24 hours). Set it as a setting per environment, and use a value EMQX accepts for MQTT 5 sessions. EMQX queues up to 1,000 messages, about 14 minutes of ingest downtime at 12 trucks.
3. **Backlog pacing in the simulator.** The drain after an outage sends up to `max_inflight` = 100 messages without pacing, but EMQX allows 10 publishes a second per client. Either pace the drain to 10 a second in the simulator, or accept EMQX slowing it down; a 1-hour backlog (360 readings) then drains in about 36 s. Before the outage demos, check what EMQX does when the limit is exceeded.
4. **Broker access rules in EMQX.** Copy `infra/mosquitto/acl` into EMQX's per-user rules, using `${username}` where Mosquitto uses `%u`, and end with an "All Users: deny #" rule. About 14 users: TRK-01 to TRK-12, cargo-ingest, and the watcher. This is done once in the EMQX console, because the docs don't show an API for it.

Connection strings and broker credentials come from environment variables, so the Compose setup on the VPS doesn't change.

## Costs and saving money

Stopping saves almost all of the cost; only small storage charges continue, so day to day we stop rather than delete. Running costs are about $0.11 an hour for the four apps (0.25 vCPU and 0.5 GB each) and about $0.02 an hour for the database. The Container Apps free grant covers roughly the first 50 app-hours each month. These are approximate US list prices; confirm them in the Azure pricing calculator.

| Resource | How to turn it off | Charged while off |
| --- | --- | --- |
| Container Apps (Consumption plan) | Scale each app to 0 replicas | Nothing; a Consumption-only environment has no base charge |
| PostgreSQL Flexible Server (B1ms) | `az postgres flexible-server stop` | Storage and backups, about $4 a month for 32 GB. **Azure restarts it on its own after 7 days.** |
| Images | Pull from GitHub Container Registry (GHCR) instead of Azure Container Registry | $0. Azure Container Registry Basic would cost about $5 a month and can't be stopped. |
| Log Analytics | Nothing to stop; set a daily cap | Billed per GB ingested, so about $0 when idle |
| EMQX Serverless | n/a | $0 on the free tier |
| Event Grid namespace (stretch only) | Can't be stopped; delete it | About $30 a month while it exists |

- **Day to day:** stop. Expect a few dollars a month, mostly database storage.
- **Breaks longer than a week, and the end of the semester:** delete the resource group, so the database doesn't restart itself and run up charges.

## Scripting plan

Four scripts using the Azure CLI (`az`), with everything in one resource group so teardown is a single command.

| Script | What it does | When we run it |
| --- | --- | --- |
| `up` | Creates the resource group, Log Analytics workspace with a daily cap, Container Apps environment, PostgreSQL server (TimescaleDB allowed and preloaded), and the four apps pulling images from GHCR. Then runs the migrate step once. Takes about 10–15 minutes, mostly the database. | Once, and again after a teardown |
| `start` | Starts the database, waits until it's ready, then scales the apps to 1 replica | Before a work session or demo |
| `stop` | Scales the apps to 0, then stops the database | After every session |
| `teardown` | `az group delete` on the resource group | End of semester, or before a break longer than a week |

EMQX is set up by hand once (broker, users, and access rules), and its host name and credentials are passed to `up` as settings. A new GitHub Actions workflow will build the images and push them to GHCR.

## Open questions and next steps

- [ ] Does Azure PostgreSQL Flexible Server offer TimescaleDB 2.17 on PostgreSQL 16, matching our `timescaledb:2.17.2-pg16` image?
- [ ] What's EMQX Serverless's maximum session expiry for MQTT 5, and what does it do when a client goes over 10 publishes a second (slow it down, drop messages, or disconnect)?
- [ ] Which Azure region? Pick one close to the EMQX region (for example, Azure East US with EMQX on AWS us-east-1).
- [ ] Do we pace the simulator's backlog drain ourselves, or let EMQX slow it down?
- [ ] Who owns the EMQX account? Setting a spend limit above $0 needs a card on file.
- [ ] Write the `up`, `start`, `stop`, and `teardown` scripts and the GHCR build workflow.
- [ ] Add TLS to the simulator and ingest (already part of the Nov 25 hardening).

## Sources

- [EMQX Cloud plans and limits](https://docs.emqx.com/en/cloud/latest/price/plans.html), [EMQX Serverless restrictions](https://docs.emqx.com/en/cloud/latest/create/restriction.html), [EMQX spend limit](https://docs.emqx.com/en/cloud/latest/deployments/spend_limit.html)
- [HiveMQ Serverless end of life](https://docs.hivemq.com/hivemq-cloud/serverless-end-of-life.html)
- [Event Grid MQTT support](https://learn.microsoft.com/en-us/azure/event-grid/mqtt-support), [Event Grid retained messages](https://learn.microsoft.com/en-us/azure/event-grid/mqtt-retain), [Event Grid client authentication](https://learn.microsoft.com/en-us/azure/event-grid/mqtt-client-authentication)
- [Azure Container Apps billing](https://learn.microsoft.com/azure/container-apps/billing)
