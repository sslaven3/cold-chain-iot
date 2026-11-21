using Cargo.Data.Repositories;
using Cargo.Data.Telemetry;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Cargo.Tests;

/// <summary>
/// Verifies telemetry persistence, deduplication,
/// buffered replay, chronological retrieval,
/// and UTC timestamp normalization against TimescaleDB.
/// </summary>
[Trait("Category", "Integration")]
public sealed class IngestPersistenceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 =
        DateTimeOffset.Parse("2026-11-20T03:00:00Z");

    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder(
            "timescale/timescaledb:2.17.2-pg16")
        .Build();

    public async ValueTask InitializeAsync()
    {
        await _db.StartAsync();

        await using var conn =
            new NpgsqlConnection(_db.GetConnectionString());

        await conn.OpenAsync();

        var dir = Path.Combine(
            AppContext.BaseDirectory,
            "db",
            "migrations");

        foreach (var file in Directory.GetFiles(dir, "*.sql")
                     .Order(StringComparer.Ordinal))
        {
            await using var cmd = new NpgsqlCommand(
                await File.ReadAllTextAsync(file),
                conn);

            await cmd.ExecuteNonQueryAsync();
        }
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private static TelemetryMessage CreateReading() => new(
        V: 1,
        TruckId: "TRK-03",
        BootId: "persistence-test",
        Seq: 100,
        EventTime: T0,
        SentTime: T0.AddSeconds(1),
        Buffered: false,
        ShipmentId: "SHIP-PERSISTENCE-TEST",
        CargoTempC: [4.5, null, 5.25],
        AmbientTempC: 22.5,
        HumidityPct: 65.5,
        LightLux: 125,
        ShockG: 0.5,
        DoorOpen: true,
        Gps: new GpsFix(33.75, -84.375, 48.5, 90),
        BatteryPct: 85.5,
        RssiDbm: -72,
        BufferDepth: 0);

    [Fact]
    public async Task Valid_telemetry_is_stored_with_all_fields()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var dataSource =
            NpgsqlDataSource.Create(_db.GetConnectionString());

        var repo = new ReadingRepository(dataSource);
        var input = CreateReading();

        Assert.Equal(1, await repo.InsertAsync(input, ct));

        await using var conn =
            await dataSource.OpenConnectionAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            SELECT
                truck_id,
                boot_id,
                seq,
                event_time,
                sent_time,
                buffered,
                shipment_id,
                cargo_temp_c,
                ambient_temp_c,
                humidity_pct,
                light_lux,
                shock_g,
                door_open,
                lat,
                lon,
                speed_kph,
                heading,
                battery_pct,
                rssi_dbm,
                buffer_depth,
                received_at
            FROM readings
            WHERE truck_id = 'TRK-03'
              AND boot_id = 'persistence-test'
            """,
            conn);

        await using var row =
            await cmd.ExecuteReaderAsync(ct);

        Assert.True(await row.ReadAsync(ct));

        Assert.Equal(input.TruckId, row.GetString(0));
        Assert.Equal(input.BootId, row.GetString(1));
        Assert.Equal(input.Seq, row.GetInt64(2));
        Assert.Equal(input.EventTime.UtcDateTime, row.GetDateTime(3));
        Assert.Equal(input.SentTime.UtcDateTime, row.GetDateTime(4));
        Assert.Equal(input.Buffered, row.GetBoolean(5));
        Assert.Equal(input.ShipmentId, row.GetString(6));

        var temperatures = row.GetFieldValue<float?[]>(7);

        Assert.Equal(
            new float?[] { 4.5f, null, 5.25f },
            temperatures);

        Assert.Equal(22.5f, row.GetFloat(8));
        Assert.Equal(65.5f, row.GetFloat(9));
        Assert.Equal(125f, row.GetFloat(10));
        Assert.Equal(0.5f, row.GetFloat(11));
        Assert.Equal(input.DoorOpen, row.GetBoolean(12));
        Assert.Equal(input.Gps.Lat, row.GetDouble(13));
        Assert.Equal(input.Gps.Lon, row.GetDouble(14));
        Assert.Equal(48.5f, row.GetFloat(15));
        Assert.Equal(90f, row.GetFloat(16));
        Assert.Equal(85.5f, row.GetFloat(17));
        Assert.Equal(-72f, row.GetFloat(18));
        Assert.Equal(input.BufferDepth, row.GetInt32(19));

        Assert.False(row.IsDBNull(20));
        Assert.False(await row.ReadAsync(ct));
    }

    [Fact]
    public async Task Duplicate_telemetry_is_stored_only_once()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var dataSource =
            NpgsqlDataSource.Create(_db.GetConnectionString());

        var repo = new ReadingRepository(dataSource);
        var input = CreateReading();

        Assert.Equal(1, await repo.InsertAsync(input, ct));
        Assert.Equal(0, await repo.InsertAsync(input, ct));

        var readings = await repo.ListAsync(
            input.TruckId,
            null,
            null,
            100,
            ct);

        Assert.Single(readings);
    }

    [Fact]
    public async Task Buffered_replay_preserves_original_event_time()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var dataSource =
            NpgsqlDataSource.Create(_db.GetConnectionString());

        var repo = new ReadingRepository(dataSource);

        var input = CreateReading() with
        {
            Buffered = true,
            EventTime = T0,
            SentTime = T0.AddMinutes(30),
            BufferDepth = 10
        };

        Assert.Equal(1, await repo.InsertAsync(input, ct));

        var readings = await repo.ListAsync(
            input.TruckId,
            null,
            null,
            100,
            ct);

        var reading = Assert.Single(readings);

        Assert.True(reading.Buffered);
        Assert.Equal(T0.UtcDateTime, reading.EventTime);

        Assert.Equal(
            T0.AddMinutes(30).UtcDateTime,
            reading.SentTime);

        Assert.Equal(10, reading.BufferDepth);
    }

    [Fact]
    public async Task Readings_are_retrieved_in_event_time_order()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var dataSource =
            NpgsqlDataSource.Create(_db.GetConnectionString());

        var repo = new ReadingRepository(dataSource);

        var first = CreateReading() with
        {
            Seq = 1,
            EventTime = T0,
            SentTime = T0.AddMinutes(5),
            Buffered = true
        };

        var second = CreateReading() with
        {
            Seq = 2,
            EventTime = T0.AddSeconds(10),
            SentTime = T0.AddMinutes(5),
            Buffered = true
        };

        var third = CreateReading() with
        {
            Seq = 3,
            EventTime = T0.AddSeconds(20),
            SentTime = T0.AddSeconds(21),
            Buffered = false
        };

        // Deliberately persist readings out of event-time order.
        Assert.Equal(1, await repo.InsertAsync(third, ct));
        Assert.Equal(1, await repo.InsertAsync(first, ct));
        Assert.Equal(1, await repo.InsertAsync(second, ct));

        var ascending = await repo.ListAsync(
            first.TruckId,
            null,
            null,
            100,
            ct,
            ascending: true);

        var descending = await repo.ListAsync(
            first.TruckId,
            null,
            null,
            100,
            ct,
            ascending: false);

        Assert.Equal(
            new long[] { 1, 2, 3 },
            ascending.Select(r => r.Seq).ToArray());

        Assert.Equal(
            new long[] { 3, 2, 1 },
            descending.Select(r => r.Seq).ToArray());
    }

    [Fact]
    public async Task Telemetry_timestamps_with_offsets_are_normalized_to_utc()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var dataSource =
            NpgsqlDataSource.Create(_db.GetConnectionString());

        var repo = new ReadingRepository(dataSource);

        var eventTime =
            DateTimeOffset.Parse("2026-11-20T02:00:00-05:00");

        var sentTime =
            DateTimeOffset.Parse("2026-11-20T02:05:00-05:00");

        var input = CreateReading() with
        {
            EventTime = eventTime,
            SentTime = sentTime,
            Buffered = true
        };

        Assert.Equal(1, await repo.InsertAsync(input, ct));

        var readings = await repo.ListAsync(
            input.TruckId,
            null,
            null,
            100,
            ct);

        var reading = Assert.Single(readings);

        Assert.Equal(eventTime.UtcDateTime, reading.EventTime);
        Assert.Equal(sentTime.UtcDateTime, reading.SentTime);
    }
}
