using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;

namespace Cargo.Tests;

/// <summary>POST /api/shipments/{id}/reviews and the reviews in ShipmentDetail.</summary>
[Trait("Category", "Integration")]
public sealed class ReviewEndpointTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    [Fact]
    public async Task Review_IsRecordedWithAuditEntry()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await ArrivedShipmentAsync();
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync($"/api/shipments/{id}/reviews",
            new { outcome = "Concern Found", reviewer = "qc.sean", notes = "  Sampled 6 cans: flat.  " }, ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("Concern Found", detail.GetProperty("reviewOutcome").GetString());
        var review = Assert.Single(detail.GetProperty("reviews").EnumerateArray());
        Assert.Equal("qc.sean", review.GetProperty("reviewer").GetString());
        Assert.Equal("Sampled 6 cans: flat.", review.GetProperty("notes").GetString());

        var audit = await db.Connection.ExecuteScalarAsync<string>(
            """
            SELECT details->>'outcome' FROM audit_log
            WHERE entity = 'review' AND entity_id = @Id AND action = 'recorded' AND actor = 'qc.sean';
            """,
            new { Id = id });
        Assert.Equal("Concern Found", audit);
    }

    [Fact]
    public async Task SecondReview_KeepsHistory_AndLatestOutcomeWins()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await ArrivedShipmentAsync();
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        await client.PostAsJsonAsync($"/api/shipments/{id}/reviews",
            new { outcome = "Not Enough Information", reviewer = "qc.a" }, ct);
        var second = await client.PostAsJsonAsync($"/api/shipments/{id}/reviews",
            new { outcome = "No Concern Found", reviewer = "qc.b", notes = "Lab results came back fine." }, ct);

        var detail = await second.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("No Concern Found", detail.GetProperty("reviewOutcome").GetString());
        Assert.Equal(
            ["Not Enough Information", "No Concern Found"],
            detail.GetProperty("reviews").EnumerateArray()
                .Select(r => r.GetProperty("outcome").GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null,
            detail.GetProperty("reviews")[0].GetProperty("notes").ValueKind);
    }

    [Fact]
    public async Task Review_NotArrived_Returns409()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        // SHIP-0009 is seeded as scheduled.
        var response = await client.PostAsJsonAsync("/api/shipments/SHIP-0009/reviews",
            new { outcome = "No Concern Found", reviewer = "qc.sean" }, ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Review_UnknownShipment_Returns404()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync("/api/shipments/DOES-NOT-EXIST/reviews",
            new { outcome = "No Concern Found", reviewer = "qc.sean" }, ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Review_InvalidFields_Returns400WithEveryError()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync("/api/shipments/ANY/reviews",
            new { outcome = "Looks fine", reviewer = " ", notes = new string('x', 2001) }, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("errors");
        foreach (var field in new[] { "outcome", "reviewer", "notes" })
            Assert.True(errors.TryGetProperty(field, out _), $"missing error for {field}");
    }

    [Fact]
    public async Task Review_WithoutKey_Returns401()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await ArrivedShipmentAsync();
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync($"/api/shipments/{id}/reviews",
            new { outcome = "No Concern Found", reviewer = "qc.sean" }, ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SeededReview_IsInShipmentDetail()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var detail = await client.GetFromJsonAsync<JsonElement>("/api/shipments/SHIP-0002", ct);

        var review = Assert.Single(detail.GetProperty("reviews").EnumerateArray());
        Assert.Equal(detail.GetProperty("reviewOutcome").GetString(),
            review.GetProperty("outcome").GetString());
        Assert.Equal("qc.demo", review.GetProperty("reviewer").GetString());
    }

    /// <summary>An arrived shipment on a truck of its own, so trip windows never collide.</summary>
    private async Task<string> ArrivedShipmentAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var truck = $"TST-REV-{suffix}";
        var id = $"REV-{suffix}";
        await db.Connection.ExecuteAsync(
            """
            INSERT INTO trucks (truck_id, carrier_id) VALUES (@Truck, 'ridge-freight');
            INSERT INTO shipments (shipment_id, batch_id, beer_name, brewer, container_type,
                                   profile_id, carrier_id, truck_id, origin_name,
                                   destination_name, departed_at, arrived_at)
            VALUES (@Id, 'b', 'Review Pils', 'Test', 'can', 'can-std', 'ridge-freight', @Truck,
                    'A', 'B', '2024-05-01T12:00Z', '2024-05-01T16:00Z');
            """,
            new { Truck = truck, Id = id });
        return id;
    }
}
