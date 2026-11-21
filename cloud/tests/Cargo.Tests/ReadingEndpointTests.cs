
using System.Net;

namespace Cargo.Tests;

public sealed class ReadingEndpointTests
{
    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task GetReadings_InvalidLimit_ReturnsBadRequest(int limit)
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/readings/?limit={limit}", ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetReadings_ReversedTimeRange_ReturnsBadRequest()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/readings/?from=2026-11-04T14:00:00Z&to=2026-11-04T12:00:00Z", ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetReadings_InvalidTimestamp_ReturnsBadRequest()
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/readings/?from=not-a-date", ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/readings?order=invalid")]
    [InlineData("/api/readings?all=true")]
    [InlineData("/api/readings?shipmentId=SHIP-0003&all=true&limit=10")]
    public async Task InvalidReadingOptions_ReturnBadRequest(
    string url)
    {
        var ct = TestContext.Current.CancellationToken;

        using var factory = new CargoApiFactory(CargoApiFactory.NoDatabase);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(url, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
