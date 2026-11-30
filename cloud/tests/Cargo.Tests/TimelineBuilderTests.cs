using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cargo.Data.Models;
using Cargo.Data.Timelines;

namespace Cargo.Tests;

/// <summary>The timeline rules (contracts/api-draft.md), without a database.</summary>
public sealed class TimelineBuilderTests
{
    private static readonly DateTime Departed = new(2026, 8, 4, 14, 0, 0, DateTimeKind.Utc);

    private static Reading At(double minute, float? temp1 = 4f, float? temp2 = 5f,
        bool buffered = false, bool door = false, float? ambient = 20f) => new()
    {
        EventTime = Departed.AddMinutes(minute),
        CargoTempC = [temp1, temp2],
        Buffered = buffered,
        DoorOpen = door,
        AmbientTempC = ambient,
    };

    private static Excursion Exc(double startMin, double? endMin) => new(
        1, "heat", Departed.AddMinutes(startMin), endMin is null ? null : Departed.AddMinutes(endMin.Value),
        31f, null, Departed, "live", 100f);

    [Fact]
    public void NotDeparted_IsEmpty()
    {
        var t = TimelineBuilder.Build("S", null, null, [], [At(1)], DateTime.UtcNow);

        Assert.Null(t.From);
        Assert.Null(t.To);
        Assert.Empty(t.Bands);
        Assert.Empty(t.Series);
        Assert.Equal(5, t.BucketMinutes);
    }

    [Fact]
    public void Bands_TakeTheFirstStateThatApplies()
    {
        // 0-5 live readings, 5-10 none, 10-15 only buffered, 15-20 live but an excursion
        // overlaps, 20-22 live (the last band is cut at arrival).
        var readings = new[]
        {
            At(1), At(4),
            At(11, buffered: true), At(14, buffered: true),
            At(16), At(18),
            At(21),
        };

        var t = TimelineBuilder.Build("S", Departed, Departed.AddMinutes(22),
            [Exc(17, 18)], readings, DateTime.UtcNow);

        Assert.Equal(["safe", "no_data", "backfilled", "excursion", "safe"],
            t.Bands.Select(b => b.State));
        Assert.Equal([2, 0, 2, 2, 1], t.Bands.Select(b => b.Readings));
        Assert.Equal(Departed.AddMinutes(22), t.Bands[^1].End);
        Assert.Null(t.Bands[1].CargoMinC);
        Assert.Equal((4f, 5f), (t.Bands[0].CargoMinC!.Value, t.Bands[0].CargoMaxC!.Value));
    }

    [Fact]
    public void NoData_WinsOverAnExcursion_AndExcursionEndsAreInclusive()
    {
        // The excursion ends exactly at 10:00, the start of the third band.
        var readings = new[] { At(1), At(11) };

        var t = TimelineBuilder.Build("S", Departed, Departed.AddMinutes(15),
            [Exc(2, 10)], readings, DateTime.UtcNow);

        Assert.Equal(["excursion", "no_data", "excursion"], t.Bands.Select(b => b.State));
    }

    [Fact]
    public void OpenExcursion_RunsToTheEndOfTheWindow()
    {
        var readings = new[] { At(1), At(6), At(11) };

        var t = TimelineBuilder.Build("S", Departed, Departed.AddMinutes(15),
            [Exc(7, null)], readings, DateTime.UtcNow);

        Assert.Equal(["safe", "excursion", "excursion"], t.Bands.Select(b => b.State));
    }

    [Fact]
    public void Series_HasOnePointPerMinuteWithATemperature()
    {
        var readings = new[]
        {
            At(0.1, temp1: 3f, temp2: 6f, ambient: 10f),
            At(0.6, temp1: 4f, temp2: null, ambient: 20f, door: true, buffered: true),
            At(1.2, temp1: null, temp2: null),          // every probe failed: no point
            At(2.5, temp1: 7f, temp2: 8f, ambient: null, buffered: true),
        };

        var t = TimelineBuilder.Build("S", Departed, Departed.AddMinutes(5), [], readings, DateTime.UtcNow);

        Assert.Equal([Departed, Departed.AddMinutes(2)], t.Series.Select(p => p.T));
        var first = t.Series[0];
        Assert.Equal((3f, 6f, 15d, true, false),
            (first.CargoMinC, first.CargoMaxC, first.AmbientC!.Value, first.DoorOpen, first.Buffered));
        Assert.Null(t.Series[1].AmbientC);
        Assert.True(t.Series[1].Buffered);
    }

    [Fact]
    public void InTransit_RunsToNow_AndIgnoresReadingsOutsideTheWindow()
    {
        var now = Departed.AddMinutes(12);
        var readings = new[] { At(-3), At(1), At(11), At(30) };

        var t = TimelineBuilder.Build("S", Departed, null, [], readings, now);

        Assert.Equal(now, t.To);
        Assert.Equal(3, t.Bands.Count);
        Assert.Equal(2, t.Bands.Sum(b => b.Readings));
        Assert.Equal(2, t.Series.Count);
    }
}

/// <summary>GET /api/shipments/{id}/timeline against the dev seed.</summary>
[Trait("Category", "Integration")]
public sealed class TimelineEndpointTests(SeededDatabase db) : IClassFixture<SeededDatabase>
{
    [Fact]
    public async Task Timeline_CoversTheTripInFiveMinuteBands()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var detail = await client.GetFromJsonAsync<JsonElement>("/api/shipments/SHIP-0003", ct);
        var t = await client.GetFromJsonAsync<JsonElement>("/api/shipments/SHIP-0003/timeline", ct);

        var departed = detail.GetProperty("departedAt").GetDateTimeOffset();
        var arrived = detail.GetProperty("arrivedAt").GetDateTimeOffset();
        Assert.Equal(departed, t.GetProperty("from").GetDateTimeOffset());
        Assert.Equal(arrived, t.GetProperty("to").GetDateTimeOffset());

        var bands = t.GetProperty("bands").EnumerateArray().ToList();
        Assert.Equal((int)Math.Ceiling((arrived - departed).TotalMinutes / 5), bands.Count);
        // SHIP-0003 is seeded with a freeze excursion.
        Assert.Contains(bands, b => b.GetProperty("state").GetString() == "excursion");
        Assert.True(bands.Sum(b => b.GetProperty("readings").GetInt32()) > 1000);
        Assert.NotEmpty(t.GetProperty("series").EnumerateArray());
    }

    [Fact]
    public async Task Timeline_ScheduledShipment_IsEmpty_AndUnknownIs404()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        var scheduled = await client.GetFromJsonAsync<JsonElement>("/api/shipments/SHIP-0009/timeline", ct);
        var unknown = await client.GetAsync("/api/shipments/DOES-NOT-EXIST/timeline", ct);

        Assert.Equal(JsonValueKind.Null, scheduled.GetProperty("from").ValueKind);
        Assert.Empty(scheduled.GetProperty("bands").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }
}
