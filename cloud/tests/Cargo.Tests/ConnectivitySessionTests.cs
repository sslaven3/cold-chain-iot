using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Cargo.Data.Repositories;
using Cargo.Data.Telemetry;
using Cargo.Ingest;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Cargo.Tests;

/// <summary>The status topic: contract validation and deserialization (no database).</summary>
public sealed class StatusValidatorTests
{
    private static readonly Lazy<StatusValidator> validator =
        new(() => new StatusValidator(NullLogger<StatusValidator>.Instance));

    private static byte[] Example() => File.ReadAllBytes(
        Path.Combine(AppContext.BaseDirectory, "contracts", "examples", "status.example.json"));

    [Fact]
    public void Example_status_passes_validation() => Assert.True(validator.Value.Validate(Example()));

    [Fact]
    public void Unknown_state_fails_validation() => Assert.False(validator.Value.Validate(
        Encoding.UTF8.GetBytes("""{"v":1,"truck_id":"TRK-01","state":"sleeping","boot_id":null,"at":null}""")));

    [Fact]
    public void Example_status_deserializes_from_snake_case()
    {
        StatusMessage? s = JsonSerializer.Deserialize<StatusMessage>(Example(), TelemetryJson.Options);

        Assert.NotNull(s);
        Assert.Equal("TRK-07", s.TruckId);
        Assert.Equal("offline", s.State);
        Assert.Equal("b3f1", s.BootId);
        Assert.Null(s.At);
    }
}

/// <summary>ConnectivitySessionRepository against a real TimescaleDB container (needs Docker).</summary>
[Trait("Category", "Integration")]
public sealed class ConnectivitySessionRepositoryTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-11-20T03:00:00Z");

    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder("timescale/timescaledb:2.17.2-pg16").Build();

    public async ValueTask InitializeAsync()
    {
        await _db.StartAsync();
        await using var conn = new NpgsqlConnection(_db.GetConnectionString());
        await conn.OpenAsync();
        var dir = Path.Combine(AppContext.BaseDirectory, "db", "migrations");
        foreach (var file in Directory.GetFiles(dir, "*.sql").Order(StringComparer.Ordinal))
        {
            await using var cmd = new NpgsqlCommand(await File.ReadAllTextAsync(file), conn);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private static StatusMessage Status(string state, string? boot = "b1") => new(1, "TRK-05", state, boot, null);

    private async Task<List<(string State, string Source, string? Boot, DateTime Start, DateTime? End)>> Sessions(
        NpgsqlDataSource dataSource, CancellationToken ct)
    {
        var rows = new List<(string, string, string?, DateTime, DateTime?)>();
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT state, source, boot_id, started_at, ended_at FROM connectivity_sessions " +
            "WHERE truck_id = 'TRK-05' ORDER BY started_at, id", conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add((r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.GetDateTime(3).ToUniversalTime(), r.IsDBNull(4) ? null : r.GetDateTime(4).ToUniversalTime()));
        }
        return rows;
    }

    [Fact]
    public async Task Status_changes_become_back_to_back_sessions_and_repeats_are_ignored()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var dataSource = NpgsqlDataSource.Create(_db.GetConnectionString());
        var repo = new ConnectivitySessionRepository(dataSource);

        Assert.Equal(1, await repo.ApplyStatusAsync(Status("online"), T0, ct));
        // Retained copy re-sent when ingest resubscribes: same state, same boot.
        Assert.Equal(0, await repo.ApplyStatusAsync(Status("online"), T0.AddMinutes(1), ct));
        // Last Will: closes the online session and opens an offline one.
        Assert.Equal(1, await repo.ApplyStatusAsync(Status("offline"), T0.AddMinutes(10), ct));
        Assert.Equal(0, await repo.ApplyStatusAsync(Status("offline"), T0.AddMinutes(11), ct));
        Assert.Equal(1, await repo.ApplyStatusAsync(Status("online"), T0.AddMinutes(30), ct));

        var s = await Sessions(dataSource, ct);
        Assert.Equal(3, s.Count);
        Assert.Equal(("online", "status", "b1", T0.UtcDateTime, T0.AddMinutes(10).UtcDateTime), (s[0].State, s[0].Source, s[0].Boot, s[0].Start, s[0].End));
        Assert.Equal(("offline", "lwt", T0.AddMinutes(10).UtcDateTime, T0.AddMinutes(30).UtcDateTime), (s[1].State, s[1].Source, s[1].Start, s[1].End.Value));
        Assert.Equal(("online", T0.AddMinutes(30).UtcDateTime, (DateTime?)null), (s[2].State, s[2].Start, s[2].End));
    }

    [Fact]
    public async Task A_new_boot_while_online_starts_a_new_session()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var dataSource = NpgsqlDataSource.Create(_db.GetConnectionString());
        var repo = new ConnectivitySessionRepository(dataSource);

        Assert.Equal(1, await repo.ApplyStatusAsync(Status("online", "b1"), T0, ct));
        // The truck rebooted without its offline reaching us: a new boot id is a new session.
        Assert.Equal(1, await repo.ApplyStatusAsync(Status("online", "b2"), T0.AddMinutes(5), ct));

        var s = await Sessions(dataSource, ct);
        Assert.Equal(2, s.Count);
        Assert.Equal(("b1", T0.AddMinutes(5).UtcDateTime), (s[0].Boot, s[0].End!.Value));
        Assert.Equal(("b2", (DateTime?)null), (s[1].Boot, s[1].End));
    }
}
