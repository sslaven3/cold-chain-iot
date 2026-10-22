using Npgsql;
using Testcontainers.PostgreSql;

namespace Cargo.Tests;

/// <summary>
/// db/seed/dev_seed.sql must fill every table, stay internally consistent (verdicts match
/// the excursions and gaps derived from the readings) and be safe to apply twice.
/// </summary>
/// <summary>One migrated + seeded TimescaleDB shared by every test in <see cref="SeedTests"/>.</summary>
public sealed class SeededDatabase : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder("timescale/timescaledb:2.17.2-pg16").Build();

    public NpgsqlConnection Connection { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _db.StartAsync();
        Connection = new NpgsqlConnection(_db.GetConnectionString());
        await Connection.OpenAsync();
        await ApplyAsync("migrations");
        await ApplyAsync("seed");
    }

    public async ValueTask DisposeAsync()
    {
        await Connection.DisposeAsync();
        await _db.DisposeAsync();
    }

    public async Task ApplyAsync(string folder)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "db", folder);
        foreach (var file in Directory.GetFiles(dir, "*.sql").Order(StringComparer.Ordinal))
        {
            await using var cmd = new NpgsqlCommand(await File.ReadAllTextAsync(file), Connection);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}

[Trait("Category", "Integration")]
public class SeedTests(SeededDatabase db) : IClassFixture<SeededDatabase>
{
    private Task ApplyAsync(string folder) => db.ApplyAsync(folder);

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, db.Connection);
        return (T)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    public static TheoryData<string> Tables =>
    [
        "carriers", "trucks", "devices", "product_profiles", "shipments", "readings",
        "device_events", "connectivity_sessions", "coverage_gaps", "excursions", "alerts",
        "reviews", "audit_log", "ingest_stats", "rejected_messages",
    ];

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task Every_table_has_rows(string table) =>
        Assert.True(await ScalarAsync<long>($"SELECT count(*) FROM {table}") > 0, table);

    [Fact]
    public async Task Applying_twice_is_a_no_op()
    {
        var before = await ScalarAsync<long>("SELECT count(*) FROM readings");
        await ApplyAsync("seed");
        Assert.Equal(before, await ScalarAsync<long>("SELECT count(*) FROM readings"));
        Assert.False(await ScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM pg_namespace WHERE nspname = 'dev_seed')"));
    }

    [Fact]
    public async Task Flag_types_match_the_derived_excursions()
    {
        var mismatches = await ScalarAsync<long>("""
            SELECT count(*) FROM shipments s
            WHERE s.flag_types::text[] IS DISTINCT FROM ARRAY(
                SELECT DISTINCT e.excursion_type FROM excursions e
                WHERE e.shipment_id = s.shipment_id ORDER BY 1)
            """);
        Assert.Equal(0, mismatches);
    }

    [Fact]
    public async Task Incomplete_verdicts_have_lost_readings_and_others_do_not()
    {
        // "Never a false safe": a lost coverage gap must make the verdict Incomplete.
        var mismatches = await ScalarAsync<long>("""
            SELECT count(*) FROM shipments s
            WHERE (s.verdict LIKE '%Incomplete%') IS DISTINCT FROM EXISTS (
                SELECT 1 FROM coverage_gaps g
                JOIN readings r ON r.truck_id = g.truck_id AND r.boot_id = g.boot_id
                WHERE r.shipment_id = s.shipment_id AND g.state = 'lost')
            """);
        Assert.Equal(0, mismatches);
    }

    [Fact]
    public async Task Outage_heat_soak_is_detected_retroactively_after_reconnect()
    {
        Assert.Equal("retroactive", await ScalarAsync<string>(
            "SELECT detection FROM excursions WHERE shipment_id = 'SHIP-0005'"));
        // Started while the truck was offline; found only once the backlog arrived
        // (gap_end_time = the first reading after the outage, i.e. reconnect).
        Assert.True(await ScalarAsync<bool>("""
            SELECT bool_and(e.started_at < g.gap_end_time AND e.detected_at > g.gap_end_time)
            FROM excursions e, coverage_gaps g
            WHERE e.shipment_id = 'SHIP-0005' AND g.boot_id = 'seed0005'
            """));
    }

    [Fact]
    public async Task Seqs_are_contiguous_per_boot_apart_from_lost_gaps()
    {
        // readings + events share one seq per boot; only lost gaps may leave holes
        var holes = await ScalarAsync<long>("""
            WITH all_seqs AS (
                SELECT truck_id, boot_id, seq FROM readings WHERE boot_id LIKE 'seed%'
                UNION ALL
                SELECT truck_id, boot_id, seq FROM device_events WHERE boot_id LIKE 'seed%'
                UNION ALL
                SELECT g.truck_id, g.boot_id, s FROM coverage_gaps g,
                       generate_series(g.seq_from, g.seq_to) AS s WHERE g.state = 'lost'
            )
            SELECT sum(max_seq - n)::bigint FROM (
                SELECT max(seq) AS max_seq, count(DISTINCT seq) AS n
                FROM all_seqs GROUP BY truck_id, boot_id
            ) AS per_boot
            """);
        Assert.Equal(0, holes);
    }
}
