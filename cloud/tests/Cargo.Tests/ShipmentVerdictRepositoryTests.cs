using Cargo.Data.Models;
using Cargo.Data.Repositories;
using Dapper;
using Npgsql;

namespace Cargo.Tests;

[Trait("Category", "Integration")]
public sealed class ShipmentVerdictRepositoryTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    private sealed class VerdictRow
    {
        public string Verdict { get; set; } = "";
        public string[] FlagTypes { get; set; } = [];
        public DateTime? VerdictUpdatedAt { get; set; }
    }

    private Task<VerdictRow> ReadAsync(string shipmentId) =>
        db.Connection.QuerySingleAsync<VerdictRow>(
            """
            SELECT verdict AS Verdict,
                   flag_types AS FlagTypes,
                   verdict_updated_at AS VerdictUpdatedAt
            FROM shipments
            WHERE shipment_id = @ShipmentId;
            """,
            new { ShipmentId = shipmentId });

    [Fact]
    public async Task VerdictChange_RaisesOneAlertPerChange()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ShipmentRepository(dataSource);

        await repository.UpdateVerdictAsync(
            shipmentId, Verdicts.Incomplete, [], ct);
        await repository.UpdateVerdictAsync(
            shipmentId, Verdicts.Flagged, [ExcursionTypes.Heat], ct);
        // No change: no alert.
        await repository.UpdateVerdictAsync(
            shipmentId, Verdicts.Flagged, [ExcursionTypes.Heat], ct);

        var alerts = (await db.Connection.QueryAsync<(string Severity, string Message)>(
            """
            SELECT severity, message FROM alerts
            WHERE shipment_id = @ShipmentId AND alert_type = 'verdict_changed'
            ORDER BY id;
            """,
            new { ShipmentId = shipmentId })).ToList();

        Assert.Equal(2, alerts.Count);
        Assert.Equal(
            ("warning", $"{shipmentId} verdict changed from Pending to {Verdicts.Incomplete}"),
            alerts[0]);
        Assert.Equal(
            ("warning", $"{shipmentId} verdict changed from {Verdicts.Incomplete} to Flagged (heat)"),
            alerts[1]);
    }

    [Fact]
    public async Task NewVerdict_IsStoredWithTimestamp()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ShipmentRepository(dataSource);

        var changed = await repository.UpdateVerdictAsync(
            shipmentId, Verdicts.Flagged, [ExcursionTypes.Heat], ct);

        var row = await ReadAsync(shipmentId);

        Assert.True(changed);
        Assert.Equal(Verdicts.Flagged, row.Verdict);
        Assert.Equal([ExcursionTypes.Heat], row.FlagTypes);
        Assert.NotNull(row.VerdictUpdatedAt);
    }

    [Fact]
    public async Task SameVerdict_KeepsTimestamp()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ShipmentRepository(dataSource);

        await repository.UpdateVerdictAsync(
            shipmentId, Verdicts.Flagged, [ExcursionTypes.Heat], ct);
        var first = await ReadAsync(shipmentId);

        var changed = await repository.UpdateVerdictAsync(
            shipmentId, Verdicts.Flagged, [ExcursionTypes.Heat], ct);
        var second = await ReadAsync(shipmentId);

        Assert.False(changed);
        Assert.Equal(first.VerdictUpdatedAt, second.VerdictUpdatedAt);
    }

    [Fact]
    public async Task ChangedFlagTypes_UpdateTheRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var shipmentId = await CreateTestShipmentAsync();

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ShipmentRepository(dataSource);

        await repository.UpdateVerdictAsync(
            shipmentId, Verdicts.Flagged, [ExcursionTypes.Heat], ct);

        var changed = await repository.UpdateVerdictAsync(
            shipmentId,
            Verdicts.Flagged,
            [ExcursionTypes.Freeze, ExcursionTypes.Heat],
            ct);

        var row = await ReadAsync(shipmentId);

        Assert.True(changed);
        Assert.Equal(
            [ExcursionTypes.Freeze, ExcursionTypes.Heat], row.FlagTypes);
    }

    [Theory]
    [InlineData("SHIP-0001")]
    [InlineData("SHIP-0004")]
    public async Task SeededShipment_KeepsItsVerdict(string shipmentId)
    {
        var ct = TestContext.Current.CancellationToken;
        var before = await ReadAsync(shipmentId);

        await using var dataSource =
            NpgsqlDataSource.Create(db.ConnectionString);

        var repository = new ShipmentRepository(dataSource);

        var changed = await repository.UpdateVerdictAsync(
            shipmentId, Verdicts.FlaggedIncomplete, [ExcursionTypes.Shock], ct);

        var after = await ReadAsync(shipmentId);

        Assert.False(changed);
        Assert.Equal(before.Verdict, after.Verdict);
        Assert.Equal(before.FlagTypes, after.FlagTypes);
        Assert.Equal(before.VerdictUpdatedAt, after.VerdictUpdatedAt);
    }

    private async Task<string> CreateTestShipmentAsync()
    {
        var shipmentId = $"TEST-{Guid.NewGuid():N}";

        await db.Connection.ExecuteAsync(
            """
            INSERT INTO shipments (
                shipment_id, batch_id, beer_name, brewer, container_type,
                profile_id, carrier_id, truck_id, origin_name, destination_name)
            SELECT @ShipmentId, 'TEST-BATCH', 'Test Lager', 'Test Brewing', 'can',
                   'can-std', carrier_id, truck_id, 'Test Origin', 'Test Destination'
            FROM trucks
            WHERE truck_id = 'TRK-01';
            """,
            new { ShipmentId = shipmentId });

        return shipmentId;
    }
}
