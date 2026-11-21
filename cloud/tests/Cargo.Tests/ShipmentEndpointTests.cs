
using System.Net;
using System.Text.Json;

namespace Cargo.Tests;

[Trait("Category", "Integration")]
public sealed class ShipmentEndpointTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    [Fact]
    public async Task GetShipments_ReturnsOk()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/shipments/", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct));

        // SHIP-0003 is seeded with a freeze excursion; SHIP-0009 hasn't departed.
        var byId = json.RootElement.EnumerateArray()
            .ToDictionary(s => s.GetProperty("shipmentId").GetString()!);

        Assert.True(byId["SHIP-0003"].GetProperty("excursionCount").GetInt32() >= 1);
        Assert.Equal(0, byId["SHIP-0009"].GetProperty("excursionCount").GetInt32());
    }

    [Fact]
    public async Task GetShipment_UnknownId_ReturnsNotFound()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/shipments/DOES-NOT-EXIST", ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetShipment_ExistingId_ReturnsCompleteDetail()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/shipments/SHIP-0003", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct));

        var shipment = json.RootElement;

        Assert.Equal("SHIP-0003",
            shipment.GetProperty("shipmentId").GetString());

        Assert.Equal("bottle",
            shipment.GetProperty("containerType").GetString());

        Assert.Equal("bottle-std",
            shipment.GetProperty("profile")
                    .GetProperty("profileId").GetString());

        var excursions = shipment.GetProperty("excursions");

        Assert.Equal(JsonValueKind.Array, excursions.ValueKind);
        Assert.NotEmpty(excursions.EnumerateArray());

        Assert.Equal(
            excursions.GetArrayLength(),
            shipment.GetProperty("excursionCount").GetInt32());

        var firstExcursion = excursions[0];

        Assert.Equal("freeze",
            firstExcursion.GetProperty("excursionType").GetString());

        Assert.True(
            firstExcursion.GetProperty("peakValue").GetDouble() < 0);
    }

    private CargoApiFactory CreateFactory() => new(db.ConnectionString);

    [Fact]
    public async Task GetShipmentReadings_AllAscending_ReturnsCompleteHistory()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/readings?shipmentId=SHIP-0003&order=asc&all=true", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct));

        var readings = json.RootElement;

        Assert.Equal(1170, readings.GetArrayLength());

        var timestamps = readings
            .EnumerateArray()
            .Select(r => r.GetProperty("eventTime")
                .GetDateTimeOffset())
            .ToArray();

        Assert.Equal(
            timestamps.OrderBy(t => t).ToArray(),
            timestamps);
    }
}
