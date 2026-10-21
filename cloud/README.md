# Cloud side (C# / .NET 10 LTS)

Owner: **Leo**. Everything between the MQTT broker and the browser.

```
cloud/
├── Cargo.sln
├── Directory.Build.props      # target framework, nullable, etc. for every project
├── Directory.Packages.props   # central NuGet versions (update policy in the file header)
├── global.json                # pins the .NET 10 SDK (any 10.0.x feature band)
├── Dockerfile                 # one image per service: --build-arg PROJECT=Cargo.Api
├── src/
│   ├── Cargo.Data/            # shared models (telemetry contract, verdicts) + Dapper repos
│   ├── Cargo.Ingest/          # Worker: MQTTnet subscriber -> batched idempotent INSERTs
│   ├── Cargo.Processor/       # Worker: excursions, gaps, verdicts, live/retroactive alerts
│   └── Cargo.Api/             # ASP.NET Core REST + SignalR + reports, Swagger at /swagger
└── tests/
    └── Cargo.Tests/           # xUnit v3; contract tests + Testcontainers integration tests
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
(`ConnectionStrings__Postgres`, `Mqtt__Password`). Compose sets these from `.env`.

## Conventions

- The schema lives in `db/migrations/*.sql`, not in C#. No EF Core migrations.
- Wire payloads are snake_case JSON; use `TelemetryJson.Options`.
- Verdict and review strings come from `Cargo.Data.Models` constants and must match the
  SQL `CHECK` constraints.
- API routes live under `/api`. Commit a snapshot of `/swagger/v1/swagger.json` to
  `contracts/openapi/openapi.json` when endpoints change.
