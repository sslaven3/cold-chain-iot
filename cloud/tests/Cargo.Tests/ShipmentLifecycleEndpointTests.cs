using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cargo.Data.Repositories;
using Dapper;
using Npgsql;

namespace Cargo.Tests;

/// <summary>
/// POST /api/shipments, /depart, and /arrive against the seeded database. Tests that
/// depart a shipment put it on a truck of their own, so the seeded trips (and each
/// other) can't make V003's one-shipment-per-truck constraint fire unexpectedly.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ShipmentLifecycleEndpointTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    private static readonly DateTime Departed = new(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Arrived = new(2024, 3, 1, 16, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Create_ValidBody_Returns201ScheduledAndPending()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync(
            "/api/shipments", Body("API-CREATE-1", "TRK-01"), ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/shipments/API-CREATE-1", response.Headers.Location?.OriginalString);

        using var json = await ReadJson(response, ct);
        var s = json.RootElement;
        Assert.Equal("API-CREATE-1", s.GetProperty("shipmentId").GetString());
        Assert.Equal("scheduled", s.GetProperty("status").GetString());
        Assert.Equal("Pending", s.GetProperty("verdict").GetString());
        Assert.Equal(JsonValueKind.Null, s.GetProperty("departedAt").ValueKind);
        Assert.Equal("Ridge Freight Co.", s.GetProperty("carrierName").GetString());
        Assert.Equal("bottle-std", s.GetProperty("profile").GetProperty("profileId").GetString());
        Assert.Equal("Morgantown", s.GetProperty("origin").GetProperty("name").GetString());
        Assert.Equal(39.63, s.GetProperty("origin").GetProperty("lat").GetDouble());

        // It shows up in the list too.
        var list = await client.GetFromJsonAsync<JsonElement>("/api/shipments", ct);
        Assert.Contains(list.EnumerateArray(),
            x => x.GetProperty("shipmentId").GetString() == "API-CREATE-1");
    }

    [Fact]
    public async Task Create_WithoutId_GeneratesOne()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync("/api/shipments", Body(null, "TRK-01"), ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await ReadJson(response, ct);
        Assert.Matches("^SHIP-[0-9A-F]{8}$", json.RootElement.GetProperty("shipmentId").GetString());
    }

    [Fact]
    public async Task Create_DuplicateId_Returns409()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync("/api/shipments", Body("SHIP-0003", "TRK-01"), ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("truckId")]
    [InlineData("carrierId")]
    [InlineData("profileId")]
    public async Task Create_UnknownReference_Returns400NamingTheField(string field)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var body = Body($"API-BADREF-{field}", "TRK-01");
        body[field] = "does-not-exist";

        var response = await client.PostAsJsonAsync("/api/shipments", body, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await HasError(response, field, ct));
    }

    [Fact]
    public async Task Create_InvalidFields_Returns400WithEveryError()
    {
        var ct = TestContext.Current.CancellationToken;
        // Validation runs before the database is touched.
        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateWriterClient();

        var body = Body("has spaces", "TRK-01");
        body["beerName"] = " ";
        body["containerType"] = "jar";
        body["destination"] = null;
        ((Dictionary<string, object?>)body["origin"]!)["lat"] = 123.0;

        var response = await client.PostAsJsonAsync("/api/shipments", body, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = await ReadJson(response, ct);
        var errors = json.RootElement.GetProperty("errors");
        foreach (var field in new[] { "shipmentId", "beerName", "containerType", "destination", "origin.lat" })
            Assert.True(errors.TryGetProperty(field, out _), $"missing error for {field}");
    }

    [Fact]
    public async Task DepartThenArrive_SetsTimesAndStatus()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-LIFE", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();
        await CreateAsync(client, "API-LIFE-1", truck, ct);

        var depart = await client.PostAsJsonAsync(
            "/api/shipments/API-LIFE-1/depart", new { at = Departed }, ct);
        Assert.Equal(HttpStatusCode.OK, depart.StatusCode);
        using (var json = await ReadJson(depart, ct))
        {
            Assert.Equal("in_transit", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(Departed, json.RootElement.GetProperty("departedAt").GetDateTime().ToUniversalTime());
        }

        var arrive = await client.PostAsJsonAsync(
            "/api/shipments/API-LIFE-1/arrive", new { at = Arrived }, ct);
        Assert.Equal(HttpStatusCode.OK, arrive.StatusCode);
        using (var json = await ReadJson(arrive, ct))
        {
            Assert.Equal("arrived", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(Arrived, json.RootElement.GetProperty("arrivedAt").GetDateTime().ToUniversalTime());
        }
    }

    [Fact]
    public async Task DepartAndArrive_WithoutBody_UseNow()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-NOW", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();
        await CreateAsync(client, "API-NOW-1", truck, ct);
        var before = DateTime.UtcNow.AddMinutes(-1);

        var depart = await client.PostAsync("/api/shipments/API-NOW-1/depart", null, ct);
        var arrive = await client.PostAsync("/api/shipments/API-NOW-1/arrive", null, ct);

        Assert.Equal(HttpStatusCode.OK, depart.StatusCode);
        Assert.Equal(HttpStatusCode.OK, arrive.StatusCode);
        using var json = await ReadJson(arrive, ct);
        Assert.True(json.RootElement.GetProperty("departedAt").GetDateTime().ToUniversalTime() > before);
        Assert.True(json.RootElement.GetProperty("arrivedAt").GetDateTime().ToUniversalTime() > before);
    }

    [Fact]
    public async Task Depart_Twice_Returns409()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-TWICE", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();
        await CreateAsync(client, "API-TWICE-1", truck, ct);

        await client.PostAsJsonAsync("/api/shipments/API-TWICE-1/depart", new { at = Departed }, ct);
        var again = await client.PostAsJsonAsync("/api/shipments/API-TWICE-1/depart", new { at = Arrived }, ct);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Depart_WhileTruckCarriesAnotherShipment_Returns409()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-BUSY", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();
        await CreateAsync(client, "API-BUSY-1", truck, ct);
        await CreateAsync(client, "API-BUSY-2", truck, ct);

        await client.PostAsJsonAsync("/api/shipments/API-BUSY-1/depart", new { at = Departed }, ct);
        var second = await client.PostAsJsonAsync(
            "/api/shipments/API-BUSY-2/depart", new { at = Departed.AddHours(1) }, ct);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        // Once the first one arrives, the second can leave after it.
        await client.PostAsJsonAsync("/api/shipments/API-BUSY-1/arrive", new { at = Arrived }, ct);
        var retry = await client.PostAsJsonAsync(
            "/api/shipments/API-BUSY-2/depart", new { at = Arrived.AddMinutes(30) }, ct);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    [Fact]
    public async Task Arrive_BeforeDeparting_Returns409()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();
        await CreateAsync(client, "API-NOTYET-1", "TRK-01", ct);

        var response = await client.PostAsync("/api/shipments/API-NOTYET-1/arrive", null, ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Arrive_Twice_Returns409()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-ARR2", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();
        await CreateAsync(client, "API-ARR2-1", truck, ct);
        await client.PostAsJsonAsync("/api/shipments/API-ARR2-1/depart", new { at = Departed }, ct);
        await client.PostAsJsonAsync("/api/shipments/API-ARR2-1/arrive", new { at = Arrived }, ct);

        var again = await client.PostAsJsonAsync(
            "/api/shipments/API-ARR2-1/arrive", new { at = Arrived.AddHours(1) }, ct);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Arrive_BeforeDepartureTime_Returns400()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-EARLY", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();
        await CreateAsync(client, "API-EARLY-1", truck, ct);
        await client.PostAsJsonAsync("/api/shipments/API-EARLY-1/depart", new { at = Departed }, ct);

        var response = await client.PostAsJsonAsync(
            "/api/shipments/API-EARLY-1/arrive", new { at = Departed.AddHours(-1) }, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await HasError(response, "at", ct));
    }

    [Theory]
    [InlineData("depart")]
    [InlineData("arrive")]
    public async Task UnknownShipment_Returns404(string action)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsync($"/api/shipments/DOES-NOT-EXIST/{action}", null, ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("2024-03-01T12:00:00")]   // no time zone
    [InlineData("2999-01-01T00:00:00Z")]  // in the future
    public async Task Depart_BadTime_Returns400(string at)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync("/api/shipments/ANY/depart", new { at }, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await HasError(response, "at", ct));
    }

    [Fact]
    public async Task LifecycleChanges_AreListedForTheProcessor()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-PROC", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();
        await CreateAsync(client, "API-PROC-1", truck, ct);
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        await client.PostAsJsonAsync("/api/shipments/API-PROC-1/depart", new { at = Departed }, ct);

        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var ids = await new ShipmentRepository(dataSource)
            .ListLifecycleChangedIdsAsync(since, DateTimeOffset.UtcNow.AddMinutes(1), ct);

        Assert.Contains("API-PROC-1", ids);

        // A seeded shipment whose trip changes is still left out.
        await db.Connection.ExecuteAsync(
            "UPDATE shipments SET lifecycle_changed_at = now() WHERE shipment_id = 'SHIP-0009';");
        var withSeed = await new ShipmentRepository(dataSource)
            .ListLifecycleChangedIdsAsync(since, DateTimeOffset.UtcNow.AddMinutes(1), ct);
        Assert.DoesNotContain("SHIP-0009", withSeed);
    }

    [Fact]
    public async Task Create_CompletedPastTrip_WorksOnATruckWithLaterTrips()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-PAST", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        // The truck already has a later, finished trip (like TRK-07's SHIP-0005).
        await CreateAsync(client, "API-PAST-LATER", truck, ct);
        await client.PostAsJsonAsync("/api/shipments/API-PAST-LATER/depart", new { at = Departed.AddDays(90) }, ct);
        await client.PostAsJsonAsync("/api/shipments/API-PAST-LATER/arrive", new { at = Arrived.AddDays(90) }, ct);

        // What the eval harness did first: a past departure alone is open-ended, so it
        // overlaps the later trip and is refused.
        await CreateAsync(client, "API-PAST-OPEN", truck, ct);
        var openEnded = await client.PostAsJsonAsync(
            "/api/shipments/API-PAST-OPEN/depart", new { at = Departed }, ct);
        Assert.Equal(HttpStatusCode.Conflict, openEnded.StatusCode);

        // Recording the whole trip at once works.
        var body = Body("API-PAST-DONE", truck);
        body["departedAt"] = Departed;
        body["arrivedAt"] = Arrived;
        var response = await client.PostAsJsonAsync("/api/shipments", body, ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await ReadJson(response, ct);
        Assert.Equal("arrived", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(Departed, json.RootElement.GetProperty("departedAt").GetDateTime().ToUniversalTime());
        Assert.Equal(Arrived, json.RootElement.GetProperty("arrivedAt").GetDateTime().ToUniversalTime());

        // The processor is told about it, so the verdict doesn't wait for new readings.
        await using var dataSource = NpgsqlDataSource.Create(db.ConnectionString);
        var changed = await new ShipmentRepository(dataSource).ListLifecycleChangedIdsAsync(
            DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1), ct);
        Assert.Contains("API-PAST-DONE", changed);
    }

    [Fact]
    public async Task Create_CompletedTripOverlappingAnother_Returns409()
    {
        var ct = TestContext.Current.CancellationToken;
        var truck = await AddTruckAsync("TST-OVERLAP", ct);
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateWriterClient();

        var first = Body("API-OVL-1", truck);
        first["departedAt"] = Departed;
        first["arrivedAt"] = Arrived;
        await client.PostAsJsonAsync("/api/shipments", first, ct);

        var second = Body("API-OVL-2", truck);
        second["departedAt"] = Departed.AddHours(1);
        second["arrivedAt"] = Arrived.AddHours(1);
        var response = await client.PostAsJsonAsync("/api/shipments", second, ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData(null, "2024-03-01T16:00:00Z")]                   // arrival without departure
    [InlineData("2024-03-01T16:00:00Z", "2024-03-01T12:00:00Z")] // arrival first
    [InlineData("2024-03-01T12:00:00", null)]                    // no time zone
    public async Task Create_BadTripTimes_Returns400(string? departedAt, string? arrivedAt)
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateWriterClient();

        var body = Body("API-BADTRIP", "TRK-01");
        body["departedAt"] = departedAt;
        body["arrivedAt"] = arrivedAt;
        var response = await client.PostAsJsonAsync("/api/shipments", body, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await HasError(response, departedAt is null || arrivedAt is not null ? "arrivedAt" : "departedAt", ct));
    }

    [Fact]
    public async Task Post_WithoutKey_Returns401_AndGetsStayOpen()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var create = await client.PostAsJsonAsync("/api/shipments", Body("API-NOKEY-1", "TRK-01"), ct);
        var depart = await client.PostAsync("/api/shipments/SHIP-0009/depart", null, ct);
        var list = await client.GetAsync("/api/shipments", ct);

        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, depart.StatusCode);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
    }

    [Fact]
    public async Task Post_WithWrongKey_Returns401()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "wrong-key");

        var response = await client.PostAsJsonAsync("/api/shipments", Body("API-BADKEY-1", "TRK-01"), ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Post_WhenServerHasNoKey_Returns403()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase, writeKey: null);
        using var client = factory.CreateWriterClient();

        var response = await client.PostAsJsonAsync("/api/shipments", Body("API-OFF-1", "TRK-01"), ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static Dictionary<string, object?> Body(string? id, string truckId) => new()
    {
        ["shipmentId"] = id,
        ["batchId"] = "API-2026-001",
        ["beerName"] = "Test Porter",
        ["brewer"] = "Test Brewing",
        ["containerType"] = "bottle",
        ["packagingMaterial"] = "amber glass",
        ["profileId"] = "bottle-std",
        ["carrierId"] = "ridge-freight",
        ["truckId"] = truckId,
        ["origin"] = new Dictionary<string, object?>
        {
            ["name"] = "Morgantown", ["zip"] = "26505", ["lat"] = 39.63, ["lon"] = -79.96,
        },
        ["destination"] = new Dictionary<string, object?>
        {
            ["name"] = "Charleston", ["zip"] = "25301", ["lat"] = 38.35, ["lon"] = -81.63,
        },
    };

    private static async Task CreateAsync(HttpClient client, string id, string truckId, CancellationToken ct)
    {
        var response = await client.PostAsJsonAsync("/api/shipments", Body(id, truckId), ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<string> AddTruckAsync(string truckId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO trucks (truck_id, carrier_id) VALUES (@id, 'ridge-freight') ON CONFLICT DO NOTHING",
            db.Connection);
        cmd.Parameters.AddWithValue("id", truckId);
        await cmd.ExecuteNonQueryAsync(ct);
        return truckId;
    }

    private static async Task<JsonDocument> ReadJson(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

    private static async Task<bool> HasError(HttpResponseMessage response, string field, CancellationToken ct)
    {
        using var json = await ReadJson(response, ct);
        return json.RootElement.TryGetProperty("errors", out var errors)
            && errors.TryGetProperty(field, out _);
    }
}
