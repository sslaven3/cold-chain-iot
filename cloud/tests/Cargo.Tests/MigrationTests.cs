using Cargo.Data.Repositories;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Cargo.Tests;

/// <summary>
/// Applies db/migrations to a real TimescaleDB container (needs Docker).
/// Run only unit tests with:  dotnet test --filter "Category!=Integration"
/// </summary>
[Trait("Category", "Integration")]
public class MigrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder("timescale/timescaledb:2.17.2-pg16").Build();

    public async ValueTask InitializeAsync() => await _db.StartAsync();
    public ValueTask DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Migrations_apply_and_readings_dedupe()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new NpgsqlConnection(_db.GetConnectionString());
        await conn.OpenAsync(ct);

        var dir = Path.Combine(AppContext.BaseDirectory, "db", "migrations");
        foreach (var file in Directory.GetFiles(dir, "*.sql").Order(StringComparer.Ordinal))
        {
            await using var cmd = new NpgsqlCommand(await File.ReadAllTextAsync(file, ct), conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // Repositories must materialize real rows (catches Dapper/Npgsql type mismatches).
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
        await using var dataSource = NpgsqlDataSource.Create(_db.GetConnectionString());
        var trucks = await new TruckRepository(dataSource).ListAsync(ct);
        Assert.Equal(15, trucks.Count);
        Assert.Equal("TRK-01", trucks[0].TruckId);

        // The idempotency key must turn a QoS 1 redelivery into a no-op.
        const string insert = """
            INSERT INTO readings (truck_id, boot_id, seq, event_time, sent_time, buffered,
                                  cargo_temp_c, door_open)
            VALUES ('TRK-01', 'b1', 1, '2026-11-12T15:00:00Z', '2026-11-12T15:00:01Z', false,
                    '{4.0,4.2}', false)
            ON CONFLICT DO NOTHING
            """;
        await using var first = new NpgsqlCommand(insert, conn);
        Assert.Equal(1, await first.ExecuteNonQueryAsync(ct));
        await using var again = new NpgsqlCommand(insert, conn);
        Assert.Equal(0, await again.ExecuteNonQueryAsync(ct));
    }
    [Fact]
    public async Task V007_backfills_processor_excursions_as_acknowledged_alerts()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new NpgsqlConnection(_db.GetConnectionString());
        await conn.OpenAsync(ct);

        async Task Run(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var dir = Path.Combine(AppContext.BaseDirectory, "db", "migrations");
        var files = Directory.GetFiles(dir, "*.sql").Order(StringComparer.Ordinal).ToList();
        var v007 = files.Single(f => Path.GetFileName(f).StartsWith("V007", StringComparison.Ordinal));

        // The schema as it was before alerts, with one excursion the processor stored.
        foreach (var file in files.TakeWhile(f => f != v007))
            await Run(await File.ReadAllTextAsync(file, ct));

        await Run("""
            INSERT INTO shipments (shipment_id, batch_id, beer_name, brewer, container_type,
                                   profile_id, carrier_id, truck_id, origin_name, destination_name)
            SELECT 'EVAL-OLD', 'b', 'Evaluation run', 'heat soak', 'can', 'can-std',
                   carrier_id, truck_id, 'Evaluation', 'Evaluation'
            FROM trucks WHERE truck_id = 'TRK-07';
            INSERT INTO excursions (shipment_id, truck_id, excursion_type, started_at, peak_value,
                                    detected_at, detection, data_completeness_pct, source)
            VALUES ('EVAL-OLD', 'TRK-07', 'heat', '2025-01-01T18:05:00Z', 35.6,
                    '2026-11-25T01:20:00Z', 'retroactive', 99.9, 'processor');
            """);

        await Run(await File.ReadAllTextAsync(v007, ct));

        await using var check = new NpgsqlCommand("""
            SELECT a.severity, a.retroactive, a.message, a.acknowledged_by,
                   a.raised_at = '2026-11-25T01:20:00Z'::timestamptz,
                   (SELECT count(*) FROM audit_log l
                    WHERE l.entity = 'alert' AND l.entity_id = a.id::text)
            FROM alerts a
            """, conn);
        await using var reader = await check.ExecuteReaderAsync(ct);

        Assert.True(await reader.ReadAsync(ct));
        Assert.Equal("critical", reader.GetString(0));
        Assert.True(reader.GetBoolean(1));
        Assert.Equal("Heat excursion on EVAL-OLD: peak 35.6 °C (96.1 °F) (found after late data arrived)",
            reader.GetString(2));
        Assert.Equal("V007 backfill", reader.GetString(3));
        Assert.True(reader.GetBoolean(4));
        Assert.Equal(1L, reader.GetInt64(5));
        Assert.False(await reader.ReadAsync(ct));
    }
    [Fact]
    public async Task V010_marks_shipments_seeded_by_all_three_old_rules()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new NpgsqlConnection(_db.GetConnectionString());
        await conn.OpenAsync(ct);

        async Task Run(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var dir = Path.Combine(AppContext.BaseDirectory, "db", "migrations");
        var files = Directory.GetFiles(dir, "*.sql").Order(StringComparer.Ordinal).ToList();
        var v010 = files.Single(f => Path.GetFileName(f).StartsWith("V010", StringComparison.Ordinal));
        foreach (var file in files.TakeWhile(f => f != v010))
            await Run(await File.ReadAllTextAsync(file, ct));

        // One shipment per old rule, plus one that's not seeded.
        const string ship = """
            INSERT INTO shipments (shipment_id, batch_id, beer_name, brewer, container_type,
                                   profile_id, carrier_id, truck_id, origin_name, destination_name)
            SELECT v.id, 'b', 'x', 'x', 'can', 'can-std', t.carrier_id, t.truck_id, 'A', 'B'
            FROM trucks t, (VALUES ('SHIP-0009'), ('OLD-BOOT'), ('OLD-EXC'), ('API-SHIP')) v(id)
            WHERE t.truck_id = 'TRK-01';
            INSERT INTO readings (truck_id, boot_id, seq, event_time, sent_time, buffered,
                                  shipment_id, cargo_temp_c, door_open)
            VALUES ('TRK-01', 'seed0042', 1, '2026-01-01T00:00Z', '2026-01-01T00:00Z', false,
                    'OLD-BOOT', '{4.0}', false);
            INSERT INTO excursions (shipment_id, truck_id, excursion_type, started_at, peak_value,
                                    detected_at, detection, data_completeness_pct, source)
            VALUES ('OLD-EXC', 'TRK-01', 'heat', '2026-01-01T00:00Z', 31, now(), 'live', 100, 'seed');
            """;
        await Run(ship);
        await Run(await File.ReadAllTextAsync(v010, ct));

        await using var check = new NpgsqlCommand(
            "SELECT shipment_id, seeded FROM shipments ORDER BY shipment_id", conn);
        await using var reader = await check.ExecuteReaderAsync(ct);
        var seeded = new Dictionary<string, bool>();
        while (await reader.ReadAsync(ct))
            seeded[reader.GetString(0)] = reader.GetBoolean(1);

        Assert.Equal(
            new Dictionary<string, bool>
            {
                ["API-SHIP"] = false, ["OLD-BOOT"] = true, ["OLD-EXC"] = true, ["SHIP-0009"] = true,
            },
            seeded);
    }
}
