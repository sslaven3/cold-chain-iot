
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cargo.Tests;

public sealed class ShipmentEndpointTests
{
    [Fact]
    public async Task GetShipments_ReturnsOk()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/shipments/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetShipment_UnknownId_ReturnsNotFound()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/api/shipments/DOES-NOT-EXIST");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetShipment_ExistingId_ReturnsCompleteDetail()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/shipments/SHIP-0003");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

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

        var firstExcursion = excursions[0];

        Assert.Equal("freeze",
            firstExcursion.GetProperty("excursionType").GetString());

        Assert.True(
            firstExcursion.GetProperty("peakValue").GetDouble() < 0);
    }
}
