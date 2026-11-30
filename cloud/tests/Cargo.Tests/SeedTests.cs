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
    public string ConnectionString => _db.GetConnectionString();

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
    public async Task Every_seed_shipment_is_marked_seeded()
    {
        // V010: the processor leaves seeded shipments alone, so all ten must carry the flag.
        Assert.Equal(10L, await ScalarAsync<long>(
            "SELECT count(*) FROM shipments WHERE seeded AND shipment_id LIKE 'SHIP-00%'"));
        Assert.Equal(0L, await ScalarAsync<long>(
            "SELECT count(*) FROM shipments WHERE shipment_id LIKE 'SHIP-00%' AND NOT seeded"));
    }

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
    public async Task Time_window_rule_matches_the_device_tags_in_the_seed()
    {
        // The seed tags its readings with shipment_id; the V003 window rule must pick
        // exactly the same readings from truck + [departed_at, arrived_at).
        var mismatches = await ScalarAsync<long>("""
            SELECT count(*) FROM shipments s
            WHERE (SELECT count(*) FROM readings r WHERE r.shipment_id = s.shipment_id)
               <> (SELECT count(*) FROM readings r
                   WHERE r.truck_id = s.truck_id AND r.event_time >= s.departed_at
                     AND (s.arrived_at IS NULL OR r.event_time < s.arrived_at))
            """);
        Assert.Equal(0, mismatches);
    }

    [Fact]
    public async Task Untagged_readings_are_linked_by_truck_and_time_window()
    {
        await using var tx = await db.Connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        // SHIP-0008 is in transit on TRK-13; TRK-01 has nothing in progress.
        await InsertReadingAsync("TRK-13", "test0001", null);
        await InsertReadingAsync("TRK-01", "test0002", null);
        // A device-set shipment_id wins over the window.
        await InsertReadingAsync("TRK-13", "test0003", "SHIP-0001");

        Assert.Equal("SHIP-0008 window", await ScalarAsync<string>(
            "SELECT string_agg(shipment_id || ' ' || linked_by, ', ') FROM shipment_readings WHERE boot_id = 'test0001'"));
        Assert.Equal(0, await ScalarAsync<long>(
            "SELECT count(*) FROM shipment_readings WHERE boot_id = 'test0002'"));
        Assert.Equal("SHIP-0001 device", await ScalarAsync<string>(
            "SELECT string_agg(shipment_id || ' ' || linked_by, ', ') FROM shipment_readings WHERE boot_id = 'test0003'"));
        await tx.RollbackAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_truck_carries_one_shipment_at_a_time()
    {
        await using var tx = await db.Connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        // Allowed: scheduled (not departed) on a busy truck, and back-to-back after arrival.
        await InsertShipmentAsync("TEST-0001", "TRK-13", "NULL", "NULL");
        await InsertShipmentAsync("TEST-0002", "TRK-01",
            "(SELECT arrived_at FROM shipments WHERE shipment_id = 'SHIP-0001')", "NULL");
        // Rejected: departing while SHIP-0008 is still in transit on TRK-13.
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertShipmentAsync("TEST-0003", "TRK-13", "now() - interval '5 min'", "NULL"));
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, ex.SqlState);
        await tx.RollbackAsync(TestContext.Current.CancellationToken);
    }

    private async Task InsertReadingAsync(string truck, string boot, string? shipment)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO readings (truck_id, boot_id, seq, event_time, sent_time, buffered,
                                  shipment_id, cargo_temp_c, door_open)
            VALUES (@truck, @boot, 1, now(), now(), false, @shipment, '{4.0,4.1}', false)
            """, db.Connection);
        cmd.Parameters.AddWithValue("truck", truck);
        cmd.Parameters.AddWithValue("boot", boot);
        cmd.Parameters.AddWithValue("shipment", (object?)shipment ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task InsertShipmentAsync(string id, string truck, string departedSql, string arrivedSql)
    {
        await using var cmd = new NpgsqlCommand($"""
            INSERT INTO shipments (shipment_id, batch_id, beer_name, brewer, container_type,
                                   profile_id, carrier_id, truck_id, origin_name,
                                   destination_name, departed_at, arrived_at)
            SELECT @id, 'TEST', 'Test Lager', 'Test Brewing', 'can', 'can-std', carrier_id,
                   truck_id, 'Morgantown', 'Elkins', {departedSql}, {arrivedSql}
            FROM trucks WHERE truck_id = @truck
            """, db.Connection);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("truck", truck);
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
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
