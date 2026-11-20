using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cargo.Data.Repositories;
using Cargo.Data.Telemetry;
using Cargo.Ingest;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Cargo.Tests;

/// <summary>The events topic: contract validation and deserialization (no database).</summary>
public sealed class DeviceEventValidatorTests
{
    private static readonly Lazy<DeviceEventValidator> validator =
        new(() => new DeviceEventValidator(NullLogger<DeviceEventValidator>.Instance));

    internal static byte[] Example() => File.ReadAllBytes(
        Path.Combine(AppContext.BaseDirectory, "contracts", "examples", "event.example.json"));

    private static byte[] With(Action<JsonObject> change)
    {
        JsonObject json = JsonNode.Parse(Example())!.AsObject();
        change(json);
        return Encoding.UTF8.GetBytes(json.ToJsonString());
    }

    [Fact]
    public void Example_event_passes_validation() => Assert.True(validator.Value.Validate(Example()));

    [Fact]
    public void Unknown_event_type_fails_validation() =>
        Assert.False(validator.Value.Validate(With(j => j["type"] = "teleported")));

    [Fact]
    public void Telemetry_fields_on_the_events_topic_fail_validation() =>
        Assert.False(validator.Value.Validate(With(j => j["cargo_temp_c"] = new JsonArray(4.0))));

    [Fact]
    public void Missing_seq_fails_validation() =>
        Assert.False(validator.Value.Validate(With(j => j.Remove("seq"))));

    [Fact]
    public void Example_event_deserializes_from_snake_case()
    {
        DeviceEventMessage? e = JsonSerializer.Deserialize<DeviceEventMessage>(Example(), TelemetryJson.Options);

        Assert.NotNull(e);
        Assert.Equal("TRK-07", e.TruckId);
        Assert.Equal(18235, e.Seq);
        Assert.Equal("door_open", e.Type);
        Assert.Equal("SHIP-0042", e.ShipmentId);
        Assert.True(e.Buffered);
        Assert.Null(e.Value);
    }
}

/// <summary>DeviceEventRepository against a real TimescaleDB container (needs Docker).</summary>
[Trait("Category", "Integration")]
public sealed class DeviceEventRepositoryTests : IAsyncLifetime
{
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

    [Fact]
    public async Task Event_is_stored_once_with_its_fields()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var dataSource = NpgsqlDataSource.Create(_db.GetConnectionString());
        var repo = new DeviceEventRepository(dataSource);
        var shock = new DeviceEventMessage(1, "TRK-03", "b9", 42,
            DateTimeOffset.Parse("2026-11-20T02:00:00Z"), DateTimeOffset.Parse("2026-11-20T02:05:00Z"),
            true, null, "shock", 3.25, "pothole");

        Assert.Equal(1, await repo.InsertAsync(shock, ct));
        // A QoS 1 redelivery has the same (truck_id, boot_id, seq): no second row.
        Assert.Equal(0, await repo.InsertAsync(shock, ct));

        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT count(*), max(event_type), max(value), bool_and(buffered), max(detail), max(event_time) " +
            "FROM device_events WHERE truck_id = 'TRK-03' AND boot_id = 'b9'", conn);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await row.ReadAsync(ct));
        Assert.Equal(1L, row.GetInt64(0));
        Assert.Equal("shock", row.GetString(1));
        Assert.Equal(3.25f, row.GetFloat(2));
        Assert.True(row.GetBoolean(3));
        Assert.Equal("pothole", row.GetString(4));
        Assert.Equal(DateTime.Parse("2026-11-20T02:00:00Z").ToUniversalTime(), row.GetDateTime(5).ToUniversalTime());
    }

    [Fact]
    public async Task Event_timestamps_with_offsets_are_normalized_to_utc()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var dataSource =
            NpgsqlDataSource.Create(_db.GetConnectionString());

        var repo = new DeviceEventRepository(dataSource);

        var eventTime =
            DateTimeOffset.Parse("2026-11-20T02:00:00-05:00");

        var sentTime =
            DateTimeOffset.Parse("2026-11-20T02:05:00-05:00");

        var deviceEvent = new DeviceEventMessage(
            1,
            "TRK-03",
            "b9",
            42,
            eventTime,
            sentTime,
            true,
            null,
            "shock",
            3.25,
            "pothole");

        Assert.Equal(
            1,
            await repo.InsertAsync(deviceEvent, ct));

        await using var conn =
            await dataSource.OpenConnectionAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
        SELECT event_time, sent_time
        FROM device_events
        WHERE truck_id = 'TRK-03'
          AND boot_id = 'b9'
          AND seq = 42
        """,
            conn);

        await using var row =
            await cmd.ExecuteReaderAsync(ct);

        Assert.True(await row.ReadAsync(ct));

        Assert.Equal(
            eventTime.UtcDateTime,
            row.GetDateTime(0));

        Assert.Equal(
            sentTime.UtcDateTime,
            row.GetDateTime(1));

        Assert.False(await row.ReadAsync(ct));
    }
}
