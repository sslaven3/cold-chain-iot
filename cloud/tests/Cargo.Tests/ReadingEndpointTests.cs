
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cargo.Tests;

public sealed class ReadingEndpointTests
{
    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task GetReadings_InvalidLimit_ReturnsBadRequest(int limit)
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            $"/api/readings/?limit={limit}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetReadings_ReversedTimeRange_ReturnsBadRequest()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/api/readings/?from=2026-11-04T14:00:00Z&to=2026-11-04T12:00:00Z");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetReadings_InvalidTimestamp_ReturnsBadRequest()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/api/readings/?from=not-a-date");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
