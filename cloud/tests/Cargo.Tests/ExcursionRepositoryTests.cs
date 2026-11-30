using Cargo.Data.Excursions;
using Cargo.Data.Repositories;
using Dapper;
using Npgsql;

namespace Cargo.Tests;

[Trait("Category", "Integration")]
public sealed class ExcursionRepositoryTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    private static readonly DateTimeOffset StartTime =
        new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    private static DetectedExcursion CreateExcursion(
        int startSeconds = 0,
        int lastObservedSeconds = 20,
        double peak = 32,
        bool closed = false,
        bool buffered = false)
    {
        var start = StartTime.AddSeconds(startSeconds);

        var lastObserved =
            StartTime.AddSeconds(lastObservedSeconds);

        return new DetectedExcursion(
            "heat",
            start,
            closed ? lastObserved : null,
            lastObserved,
            peak,
            buffered);
    }

    [Fact]
    public async Task SeededShipment_IsNotModified()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        var before = await repository.ListByShipmentAsync(
            "SHIP-0003", ct);

        var truckId = await db.Connection.QuerySingleAsync<string>(
            """
            SELECT truck_id
            FROM shipments
            WHERE shipment_id = 'SHIP-0003';
            """);

        await repository.ReconcileAsync(
            "SHIP-0003",
            truckId,
            [CreateExcursion()],
            100,
            ct);

        var after = await repository.ListByShipmentAsync(
            "SHIP-0003", ct);

        Assert.NotEmpty(before);
        Assert.Equal(before.ToArray(), after.ToArray());
    }

    [Fact]
    public async Task NewExcursion_IsInserted()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [CreateExcursion()],
            75,
            ct);

        var rows = await repository.ListByShipmentAsync(
            shipmentId, ct);

        var excursion = Assert.Single(rows);

        Assert.Equal("heat", excursion.ExcursionType);
        Assert.Equal(32f, excursion.PeakValue);
        Assert.Equal("live", excursion.Detection);
        Assert.Equal(75f, excursion.DataCompletenessPct);
        Assert.Null(excursion.EndedAt);
    }

    [Fact]
    public async Task RepeatedEvaluation_DoesNotCreateDuplicates()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        var detected = new[] { CreateExcursion() };

        await repository.ReconcileAsync(
            shipmentId, "TRK-01", detected, 100, ct);

        var before = Assert.Single(
            await repository.ListByShipmentAsync(
                shipmentId, ct));

        await repository.ReconcileAsync(
            shipmentId, "TRK-01", detected, 100, ct);

        var after = Assert.Single(
            await repository.ListByShipmentAsync(
                shipmentId, ct));

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task ExistingExcursion_IsExtendedAndClosed()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [CreateExcursion()],
            80,
            ct);

        var original = Assert.Single(
            await repository.ListByShipmentAsync(
                shipmentId, ct));

        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [CreateExcursion(
            lastObservedSeconds: 40,
            peak: 35)],
            90,
            ct);

        var extended = Assert.Single(
            await repository.ListByShipmentAsync(
                shipmentId, ct));

        Assert.Equal(original.Id, extended.Id);
        Assert.Equal(original.DetectedAt, extended.DetectedAt);
        Assert.Equal(35f, extended.PeakValue);
        Assert.Equal(90f, extended.DataCompletenessPct);
        Assert.Null(extended.EndedAt);

        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [CreateExcursion(
            lastObservedSeconds: 40,
            peak: 35,
            closed: true)],
            90,
            ct);

        var closed = Assert.Single(
            await repository.ListByShipmentAsync(
                shipmentId, ct));

        Assert.Equal(original.Id, closed.Id);
        Assert.Equal(original.DetectedAt, closed.DetectedAt);

        Assert.Equal(
            StartTime.AddSeconds(40).UtcDateTime,
            closed.EndedAt);

        var lastObserved = await db.Connection
            .QuerySingleAsync<DateTime>(
                """
            SELECT last_observed_at
            FROM excursions
            WHERE id = @Id;
            """,
                new { closed.Id });

        Assert.Equal(
            StartTime.AddSeconds(40).UtcDateTime,
            lastObserved);
    }

    [Fact]
    public async Task BackfillMovingStartEarlier_UpdatesSameRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        // Found live from 12:05 ...
        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [CreateExcursion(startSeconds: 300, lastObservedSeconds: 400)],
            100,
            ct);

        var original = Assert.Single(
            await repository.ListByShipmentAsync(shipmentId, ct));

        // ... then buffered readings show it began at 12:02.
        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [CreateExcursion(
                startSeconds: 120,
                lastObservedSeconds: 500,
                buffered: true)],
            100,
            ct);

        var updated = Assert.Single(
            await repository.ListByShipmentAsync(shipmentId, ct));

        Assert.Equal(original.Id, updated.Id);
        Assert.Equal(original.DetectedAt, updated.DetectedAt);
        Assert.Equal("live", updated.Detection);
        Assert.Equal(
            StartTime.AddSeconds(120).UtcDateTime,
            updated.StartedAt);
    }

    [Fact]
    public async Task CompletenessIsStoredPerExcursion()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        var first = CreateExcursion(startSeconds: 0, lastObservedSeconds: 20, closed: true);
        var second = CreateExcursion(startSeconds: 600, lastObservedSeconds: 700);

        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [first, second],
            e => e == first ? 100 : 40,
            ct);

        var stored = await repository.ListByShipmentAsync(shipmentId, ct);

        Assert.Equal(new[] { 100f, 40f }, stored.Select(e => e.DataCompletenessPct));
    }

    [Fact]
    public async Task BufferedExcursion_IsStoredAsRetroactive()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [CreateExcursion(buffered: true)],
            100,
            ct);

        var excursion = Assert.Single(
            await repository.ListByShipmentAsync(
                shipmentId, ct));

        Assert.Equal("retroactive", excursion.Detection);
    }

    [Fact]
    public async Task ObsoleteExcursion_IsDeleted()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [CreateExcursion()],
            100,
            ct);

        Assert.Single(
            await repository.ListByShipmentAsync(
                shipmentId, ct));

        await repository.ReconcileAsync(
            shipmentId,
            "TRK-01",
            [],
            100,
            ct);

        Assert.Empty(
            await repository.ListByShipmentAsync(
                shipmentId, ct));
    }

    private sealed class AlertRow
    {
        public long? ExcursionId { get; set; }
        public string Severity { get; set; } = "";
        public bool Retroactive { get; set; }
        public string Message { get; set; } = "";
    }

    private async Task<List<AlertRow>> ExcursionAlertsAsync(string shipmentId) =>
        (await db.Connection.QueryAsync<AlertRow>(
            """
            SELECT excursion_id AS ExcursionId, severity AS Severity,
                   retroactive AS Retroactive, message AS Message
            FROM alerts
            WHERE shipment_id = @ShipmentId AND alert_type = 'excursion'
            ORDER BY id;
            """,
            new { ShipmentId = shipmentId })).AsList();

    [Fact]
    public async Task NewExcursion_RaisesOneCriticalAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        await repository.ReconcileAsync(
            shipmentId, "TRK-01", [CreateExcursion(peak: 31.2)], 100, ct);

        // Re-running with the excursion extended updates it without a second alert.
        await repository.ReconcileAsync(
            shipmentId, "TRK-01",
            [CreateExcursion(lastObservedSeconds: 60, peak: 33)], 100, ct);

        var excursion = Assert.Single(
            await repository.ListByShipmentAsync(shipmentId, ct));
        var alert = Assert.Single(await ExcursionAlertsAsync(shipmentId));

        Assert.Equal(excursion.Id, alert.ExcursionId);
        Assert.Equal("critical", alert.Severity);
        Assert.False(alert.Retroactive);
        Assert.Equal(
            $"Heat excursion on {shipmentId}: peak 31.2 °C (88.2 °F)",
            alert.Message);
    }

    [Fact]
    public async Task BufferedExcursion_RaisesRetroactiveAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        await new ExcursionRepository(dataSource).ReconcileAsync(
            shipmentId, "TRK-01", [CreateExcursion(buffered: true)], 100, ct);

        var alert = Assert.Single(await ExcursionAlertsAsync(shipmentId));

        Assert.True(alert.Retroactive);
        Assert.EndsWith("(found after late data arrived)", alert.Message);
    }

    [Fact]
    public async Task ObsoleteExcursion_IsDeletedAndItsAlertKept()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        await repository.ReconcileAsync(
            shipmentId, "TRK-01", [CreateExcursion()], 100, ct);

        var raised = Assert.Single(await ExcursionAlertsAsync(shipmentId));
        Assert.NotNull(raised.ExcursionId);

        // The excursion is no longer detected: it's deleted, and its alert
        // stays as history without the link.
        await repository.ReconcileAsync(
            shipmentId, "TRK-01", [], 100, ct);

        Assert.Empty(await repository.ListByShipmentAsync(shipmentId, ct));

        var kept = Assert.Single(await ExcursionAlertsAsync(shipmentId));
        Assert.Null(kept.ExcursionId);
        Assert.Equal(raised.Message, kept.Message);
    }

    private async Task<string> CreateTestShipmentAsync()
    {
        var shipmentId = $"TEST-{Guid.NewGuid():N}";

        const string sql = """
        INSERT INTO shipments (
            shipment_id,
            batch_id,
            beer_name,
            brewer,
            container_type,
            profile_id,
            carrier_id,
            truck_id,
            origin_name,
            destination_name
        )
        SELECT
            @ShipmentId,
            'TEST-BATCH',
            'Test Lager',
            'Test Brewing',
            'can',
            'can-std',
            carrier_id,
            truck_id,
            'Test Origin',
            'Test Destination'
        FROM trucks
        WHERE truck_id = 'TRK-01';
        """;

        await db.Connection.ExecuteAsync(
            sql,
            new { ShipmentId = shipmentId });

        return shipmentId;
    }

    [Fact]
    public async Task ScheduledSeededShipment_IsNotModified()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ExcursionRepository(dataSource);

        var before = await repository.ListByShipmentAsync(
            "SHIP-0009", ct);

        await repository.ReconcileAsync(
            "SHIP-0009",
            "TRK-14",
            [CreateExcursion()],
            100,
            ct);

        var after = await repository.ListByShipmentAsync(
            "SHIP-0009", ct);

        Assert.Empty(before);
        Assert.Empty(after);
    }
}
