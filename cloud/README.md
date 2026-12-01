# Cloud side (C# / .NET 10 LTS)

Owner: **Leo** (the committed scope). The stretch features listed below came later,
mostly from Sean.
Everything between the MQTT broker and the browser.

Committed scope (Leo is writing this by hand to learn, so it is deliberately small):

- **MQTT ingestion:** receive and deserialize telemetry.
- **Validation:** reject malformed or invalid payloads.
- **Persistence:** write readings to PostgreSQL using the shared schema.
- **Duplicate prevention:** idempotent inserts (`ON CONFLICT DO NOTHING` on the unique key).
- **REST API:** a minimal ASP.NET Core API with read-only endpoints.
- **Excursion detection:** cargo temperatures against the scenario's heat and freeze thresholds.
- **Testing:** a handful of focused unit and integration tests for ingestion, persistence
  and excursion detection.

Everything else that was planned here was moved to stretch goals (`docs/architecture-and-plan.md`
§11). Most of it was added Nov 21 – 30, 2026:

- **Ingest:** device events and online/offline sessions; certificate logins; reconnecting
  after a broker or database outage.
- **Processor:** shipment verdicts; sequence-gap tracking (`coverage_gaps`); alerts for
  excursions, verdict changes, gaps, and trucks going offline.
- **API:** shipment create, depart, and arrive; reviews; alerts and acknowledgment; the
  server-side timeline (`Cargo.Data/Timelines/TimelineBuilder.cs`); every `POST` behind
  the write key (`Endpoints/WriteKeyFilter.cs`, setting `Api:WriteKey`).
- **Live updates:** `Hubs/LiveRelay.cs` LISTENs for V009's Postgres NOTIFYs and pushes
  batched events to the dashboard through `/hubs/live` (SignalR).

Still stretch: reports, ingest batching, `ingest_stats`, and `rejected_messages`.

```
cloud/
├── Cargo.sln
├── Directory.Build.props      # target framework, nullable, etc. for every project
├── Directory.Packages.props   # central NuGet versions (update policy in the file header)
├── global.json                # pins the .NET 10 SDK (any 10.0.x feature band)
├── Dockerfile                 # one image per service: --build-arg PROJECT=Cargo.Api
├── src/
│   ├── Cargo.Data/            # shared models, Dapper repos, excursion and verdict rules, timeline builder
│   ├── Cargo.Ingest/          # Worker: MQTTnet subscriber -> validate -> idempotent INSERTs
│   ├── Cargo.Processor/       # Worker: excursions, verdicts, coverage gaps, alerts (every 15 s)
│   └── Cargo.Api/             # ASP.NET Core REST (writes need X-Api-Key), Swagger, SignalR hub /hubs/live
└── tests/
    └── Cargo.Tests/           # xUnit v3; focused unit tests + a few Testcontainers integration tests
```

## Run locally

```bash
# start just the database and broker from the repo root
docker compose up -d timescaledb migrate mosquitto

dotnet build cloud/Cargo.sln
dotnet run --project cloud/src/Cargo.Api        # http://localhost:8080/swagger
dotnet test cloud/Cargo.sln --filter "Category!=Integration"   # unit tests only
dotnet test cloud/Cargo.sln                                     # + Testcontainers (needs Docker)
```

The `appsettings.json` connection strings point at `localhost` with placeholder
passwords; override them with user secrets or environment variables
(`ConnectionStrings__Postgres`, `Mqtt__Password`, `Api__WriteKey`). Compose sets these from
`.env`. Without `Api__WriteKey` the API's `POST`s return 403.

Without a local .NET SDK, run the tests in the SDK image instead,
with Docker's socket mounted for Testcontainers:

```bash
docker run --rm -v "$PWD:/src" -w /src -v /var/run/docker.sock:/var/run/docker.sock \
  -e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal \
  mcr.microsoft.com/dotnet/sdk:10.0 dotnet test cloud/Cargo.sln
```

Ingest's MQTT login: with `Mqtt__CertFile` and `Mqtt__KeyFile` set (PEM files from
`scripts/make-mqtt-certs.sh`), it connects over TLS with that client certificate and sends
no password. `Mqtt__CaFile` pins the broker's CA; leave it empty for a broker with a public
certificate, like Azure Event Grid. Compose does this on port 8883. Without `CertFile`,
ingest uses `Mqtt__Username` and `Mqtt__Password` on plain MQTT, as before. From the host:

```bash
Mqtt__Port=8883 Mqtt__CaFile=infra/mosquitto/certs/ingest/ca.crt \
Mqtt__CertFile=infra/mosquitto/certs/ingest/cargo-ingest.crt \
Mqtt__KeyFile=infra/mosquitto/certs/ingest/cargo-ingest.key \
dotnet run --project cloud/src/Cargo.Ingest
```

## Conventions

- The schema lives in `db/migrations/*.sql`, not in C#. No EF Core migrations.
- Wire payloads are snake_case JSON; use `TelemetryJson.Options`.
- Verdict and review strings come from `Cargo.Data.Models` constants and must match the
  SQL `CHECK` constraints.
- Temperatures are °C everywhere in the cloud side; the dashboard converts to °F.
- API routes live under `/api`. Commit a snapshot of `/swagger/v1/swagger.json` to
  `contracts/openapi/openapi.json` when endpoints change, and update
  `contracts/api-draft.md`.
- Every `POST` endpoint gets `.RequireWriteKey()`; `GET`s stay open.
