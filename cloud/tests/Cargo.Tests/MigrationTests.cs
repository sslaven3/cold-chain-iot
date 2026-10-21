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
}
