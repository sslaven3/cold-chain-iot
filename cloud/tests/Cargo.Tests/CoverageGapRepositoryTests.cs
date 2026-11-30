using Cargo.Data.Repositories;
using Dapper;
using Npgsql;

namespace Cargo.Tests;

/// <summary>
/// Coverage-gap detection and resolution (CoverageGapRepository) against the seeded
/// database. Each test uses its own boot id, and asserts only on that boot's rows.
/// </summary>
[Trait("Category", "Integration")]
public sealed class CoverageGapRepositoryTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    private static readonly DateTime EventStart = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private sealed class GapRow
    {
        public long Id { get; set; }
        public long SeqFrom { get; set; }
        public long SeqTo { get; set; }
        public DateTime GapStartTime { get; set; }
        public DateTime? GapEndTime { get; set; }
        public string State { get; set; } = "";
        public DateTime? ResolvedAt { get; set; }
    }

    [Fact]
    public async Task HoleOlderThanGrace_IsRecordedOpenWithAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var (truck, boot) = await NewSourceAsync();
        await AddReadingsAsync(truck, boot, [1, 2, 3, 4, 5, 9, 10, 11, 12], now.AddMinutes(-2));

        var found = await Repo().DetectAsync(now.AddMinutes(-1), now, ct);

        Assert.True(found >= 1);
        var gap = Assert.Single(await GapsAsync(boot));
        Assert.Equal((6, 8, "open"), (gap.SeqFrom, gap.SeqTo, gap.State));
        Assert.Equal(EventTime(5), gap.GapStartTime);
        Assert.Equal(EventTime(9), gap.GapEndTime);
        Assert.Null(gap.ResolvedAt);

        Assert.Equal(
            [$"{truck}: readings seq 6-8 missing (3 readings)"],
            await GapAlertsAsync(truck));
    }

    [Fact]
    public async Task HoleNewerThanGrace_IsNotRecordedYet()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var (truck, boot) = await NewSourceAsync();
        await AddReadingsAsync(truck, boot, [1, 2, 5, 6], now.AddSeconds(-10));

        await Repo().DetectAsync(now.AddMinutes(-1), now, ct);

        Assert.Empty(await GapsAsync(boot));
    }

    [Fact]
    public async Task DeviceEventsFillTheirSeq()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var (truck, boot) = await NewSourceAsync();
        await AddReadingsAsync(truck, boot, [1, 2, 3, 5, 6], now.AddMinutes(-2));
        await db.Connection.ExecuteAsync(
            """
            INSERT INTO device_events (truck_id, boot_id, seq, event_time, sent_time,
                                       received_at, buffered, event_type)
            VALUES (@Truck, @Boot, 4, @At, @At, @Received, false, 'door_open');
            """,
            new { Truck = truck, Boot = boot, At = EventTime(4), Received = now.AddMinutes(-2) });

        await Repo().DetectAsync(now.AddMinutes(-1), now, ct);

        Assert.Empty(await GapsAsync(boot));
    }

    [Fact]
    public async Task OldHole_IsSkipped()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var (truck, boot) = await NewSourceAsync();
        await AddReadingsAsync(truck, boot, [1, 2, 7, 8], now.AddHours(-2));

        // The processor's first cycle scans from the epoch.
        await Repo().DetectAsync(DateTimeOffset.UnixEpoch, now, ct);

        Assert.Empty(await GapsAsync(boot));
        Assert.Empty(await GapAlertsAsync(truck));
    }

    [Fact]
    public async Task RepeatedDetection_RecordsTheGapOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var (truck, boot) = await NewSourceAsync();
        await AddReadingsAsync(truck, boot, [1, 2, 4, 5], now.AddMinutes(-2));

        await Repo().DetectAsync(now.AddMinutes(-1), now, ct);
        await Repo().DetectAsync(now.AddMinutes(-1), now.AddSeconds(15), ct);

        Assert.Single(await GapsAsync(boot));
        Assert.Single(await GapAlertsAsync(truck));
    }

    [Fact]
    public async Task LateArrivals_BackfillTheGap()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var (truck, boot) = await NewSourceAsync();
        await AddReadingsAsync(truck, boot, [1, 2, 6, 7], now.AddMinutes(-2));
        await Repo().DetectAsync(now.AddMinutes(-1), now, ct);

        // The truck replays what it buffered.
        await AddReadingsAsync(truck, boot, [3, 4, 5], now, buffered: true);
        var (backfilled, _) = await Repo().ResolveAsync(now, ct);

        Assert.True(backfilled >= 1);
        var gap = Assert.Single(await GapsAsync(boot));
        Assert.Equal("backfilled", gap.State);
        Assert.NotNull(gap.ResolvedAt);
        // Only the alert from when it opened.
        Assert.Single(await GapAlertsAsync(truck));

        // The filled hole isn't found again.
        await Repo().DetectAsync(now.AddMinutes(-1), now.AddMinutes(1), ct);
        Assert.Single(await GapsAsync(boot));
    }

    [Fact]
    public async Task GapStillMissingAfterLostAfter_IsLostWithAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var (truck, boot) = await NewSourceAsync();
        await AddReadingsAsync(truck, boot, [1, 2, 6, 7], now.AddMinutes(-2));
        await Repo().DetectAsync(now.AddMinutes(-1), now, ct);

        // One of the three arrives; the other two never do.
        await AddReadingsAsync(truck, boot, [4], now, buffered: true);
        await Repo().ResolveAsync(now.AddMinutes(1), ct);
        Assert.Equal("open", Assert.Single(await GapsAsync(boot)).State);

        await Repo().ResolveAsync(now + CoverageGapRepository.LostAfter + TimeSpan.FromSeconds(1), ct);

        Assert.Equal("lost", Assert.Single(await GapsAsync(boot)).State);
        Assert.Equal(
            [
                $"{truck}: readings seq 3-5 missing (3 readings)",
                $"{truck}: readings seq 3-5 lost (2 never arrived)",
            ],
            await GapAlertsAsync(truck));
    }

    [Fact]
    public async Task RecentOfflineSession_RaisesOneAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var truck = $"TST-OFF-{Guid.NewGuid():N}"[..20];
        await db.Connection.ExecuteAsync(
            "INSERT INTO trucks (truck_id, carrier_id) VALUES (@Truck, 'ridge-freight');",
            new { Truck = truck });
        await db.Connection.ExecuteAsync(
            """
            INSERT INTO connectivity_sessions (truck_id, boot_id, state, started_at, source)
            VALUES (@Truck, 'b1', 'offline', @Recent, 'lwt'),
                   (@Truck, 'b1', 'offline', @Old, 'status');
            """,
            new { Truck = truck, Recent = now.AddMinutes(-2), Old = now.AddHours(-3) });

        // First start: since is the epoch, but only the recent session counts.
        await Repo().RaiseOfflineAlertsAsync(DateTimeOffset.UnixEpoch, now, ct);
        await Repo().RaiseOfflineAlertsAsync(now.AddMinutes(-1), now, ct);

        var messages = await db.Connection.QueryAsync<string>(
            "SELECT message FROM alerts WHERE truck_id = @Truck AND alert_type = 'offline';",
            new { Truck = truck });
        Assert.Equal([$"{truck} offline (Last Will)"], messages);
    }

    [Fact]
    public async Task ShipmentDetail_ListsGapsInsideItsWindow()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var (truck, boot) = await NewSourceAsync();
        var shipmentId = $"GAPTEST-{Guid.NewGuid():N}"[..20];
        await db.Connection.ExecuteAsync(
            """
            INSERT INTO shipments (shipment_id, batch_id, beer_name, brewer, container_type,
                                   profile_id, carrier_id, truck_id, origin_name,
                                   destination_name, departed_at, arrived_at)
            VALUES (@Id, 'b', 'Gap Porter', 'Test', 'can', 'can-std', 'ridge-freight', @Truck,
                    'A', 'B', @From, @To);
            """,
            new { Truck = truck, Id = shipmentId, From = EventStart.AddMinutes(-5), To = EventStart.AddHours(1) });
        await AddReadingsAsync(truck, boot, [1, 2, 5, 6], now.AddMinutes(-2));
        await Repo().DetectAsync(now.AddMinutes(-1), now, ct);

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var detail = await new ShipmentRepository(dataSource).GetByIdAsync(shipmentId, ct);

        var gap = Assert.Single(detail!.CoverageGaps);
        Assert.Equal((boot, 3L, 4L, "open"), (gap.BootId, gap.SeqFrom, gap.SeqTo, gap.State));

        // Its alert names the shipment the truck was carrying.
        var alertShipment = await db.Connection.ExecuteScalarAsync<string>(
            "SELECT shipment_id FROM alerts WHERE truck_id = @Truck AND alert_type = 'coverage_gap';",
            new { Truck = truck });
        Assert.Equal(shipmentId, alertShipment);
    }

    private CoverageGapRepository Repo() => new(NpgsqlDataSource.Create(db.ConnectionString));

    /// <summary>A truck of the test's own and a boot id, so tests never see each other's gaps.</summary>
    private async Task<(string Truck, string Boot)> NewSourceAsync()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var truck = $"TST-{id}";
        await db.Connection.ExecuteAsync(
            "INSERT INTO trucks (truck_id, carrier_id) VALUES (@Truck, 'ridge-freight');",
            new { Truck = truck });
        return (truck, $"t-{id}");
    }

    /// <summary>Readings 10 s apart by seq, as a truck sends them.</summary>
    private static DateTime EventTime(long seq) => EventStart.AddSeconds(seq * 10);

    private async Task AddReadingsAsync(
        string truck, string boot, long[] seqs, DateTimeOffset receivedAt, bool buffered = false)
    {
        foreach (var seq in seqs)
        {
            await db.Connection.ExecuteAsync(
                """
                INSERT INTO readings (truck_id, boot_id, seq, event_time, sent_time, received_at,
                                      buffered, cargo_temp_c, door_open)
                VALUES (@Truck, @Boot, @Seq, @At, @At, @Received, @Buffered, '{4.0}', false);
                """,
                new { Truck = truck, Boot = boot, Seq = seq, At = EventTime(seq), Received = receivedAt, Buffered = buffered });
        }
    }

    private async Task<List<GapRow>> GapsAsync(string boot) =>
        (await db.Connection.QueryAsync<GapRow>(
            """
            SELECT id AS Id, seq_from AS SeqFrom, seq_to AS SeqTo, gap_start_time AS GapStartTime,
                   gap_end_time AS GapEndTime, state AS State, resolved_at AS ResolvedAt
            FROM coverage_gaps WHERE boot_id = @Boot ORDER BY seq_from;
            """,
            new { Boot = boot })).AsList();

    /// <summary>The coverage_gap alerts for a test's truck, oldest first.</summary>
    private async Task<List<string>> GapAlertsAsync(string truck) =>
        (await db.Connection.QueryAsync<string>(
            """
            SELECT message FROM alerts
            WHERE alert_type = 'coverage_gap' AND truck_id = @Truck
            ORDER BY id;
            """,
            new { Truck = truck })).AsList();
}
