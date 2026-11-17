
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace Cargo.Tests;

[Trait("Category", "Integration")]
public sealed class ShipmentEndpointTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    [Fact]
    public async Task GetShipments_ReturnsOk()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/shipments/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetShipment_UnknownId_ReturnsNotFound()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/api/shipments/DOES-NOT-EXIST");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetShipment_ExistingId_ReturnsCompleteDetail()
    {
        using var factory = CreateFactory();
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

    private WebApplicationFactory<Program> CreateFactory()
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:Postgres"] =
                                db.ConnectionString
                        });
                });
            });
    }

    [Fact]
    public async Task GetShipmentReadings_AllAscending_ReturnsCompleteHistory()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/api/readings?shipmentId=SHIP-0003&order=asc&all=true");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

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
