using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;

namespace Cargo.Tests;

/// <summary>GET /api/alerts and POST /api/alerts/{id}/acknowledge against the dev seed.</summary>
[Trait("Category", "Integration")]
public sealed class AlertEndpointTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    [Fact]
    public async Task List_ReturnsNewestFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var alerts = await client.GetFromJsonAsync<JsonElement>("/api/alerts", ct);

        var raised = alerts.EnumerateArray()
            .Select(a => a.GetProperty("raisedAt").GetDateTimeOffset())
            .ToList();
        Assert.NotEmpty(raised);
        Assert.Equal(raised.OrderByDescending(t => t), raised);

        // Every field of the dashboard's Alert type is there.
        var first = alerts[0];
        foreach (var field in new[] { "id", "shipmentId", "truckId", "excursionId", "alertType",
                     "severity", "retroactive", "message", "raisedAt", "acknowledgedAt", "acknowledgedBy" })
            Assert.True(first.TryGetProperty(field, out _), $"missing {field}");
    }

    [Fact]
    public async Task List_FiltersByShipmentAndUnacknowledged()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var forShipment = await client.GetFromJsonAsync<JsonElement>(
            "/api/alerts?shipmentId=SHIP-0007", ct);
        var open = await client.GetFromJsonAsync<JsonElement>(
            "/api/alerts?unacknowledged=true", ct);

        Assert.NotEmpty(forShipment.EnumerateArray());
        Assert.All(forShipment.EnumerateArray(),
            a => Assert.Equal("SHIP-0007", a.GetProperty("shipmentId").GetString()));
        Assert.All(open.EnumerateArray(),
            a => Assert.Equal(JsonValueKind.Null, a.GetProperty("acknowledgedAt").ValueKind));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(501)]
    public async Task List_BadLimit_Returns400(int limit)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/alerts?limit={limit}", ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Acknowledge_SetsWhoAndWhen_AndWritesAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await NewAlertAsync();
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync(
            $"/api/alerts/{id}/acknowledge", new { by = "qc.sean" }, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var alert = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("qc.sean", alert.GetProperty("acknowledgedBy").GetString());
        Assert.NotEqual(JsonValueKind.Null, alert.GetProperty("acknowledgedAt").ValueKind);

        var audit = await db.Connection.ExecuteScalarAsync<int>(
            """
            SELECT count(*) FROM audit_log
            WHERE entity = 'alert' AND entity_id = @Id
              AND action = 'acknowledged' AND actor = 'qc.sean';
            """,
            new { Id = id.ToString() });
        Assert.Equal(1, audit);

        // Once only.
        var again = await client.PostAsJsonAsync(
            $"/api/alerts/{id}/acknowledge", new { by = "qc.sean" }, ct);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Acknowledge_UnknownAlert_Returns404()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync(
            "/api/alerts/999999/acknowledge", new { by = "qc.sean" }, ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Acknowledge_WithoutName_Returns400()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync(
            "/api/alerts/1/acknowledge", new { by = "  " }, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Acknowledge_WithoutKey_Returns401()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await NewAlertAsync();
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            $"/api/alerts/{id}/acknowledge", new { by = "qc.sean" }, ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private Task<long> NewAlertAsync() =>
        db.Connection.ExecuteScalarAsync<long>(
            """
            INSERT INTO alerts (shipment_id, truck_id, alert_type, severity, message)
            VALUES ('SHIP-0005', 'TRK-07', 'offline', 'info', 'TRK-07 offline (test)')
            RETURNING id;
            """);
}
