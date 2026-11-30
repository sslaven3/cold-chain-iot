using Cargo.Data.Models;

namespace Cargo.Data.Timelines;

/// <summary>GET /api/shipments/{id}/timeline. Matches `Timeline` in web/src/api/types.ts.</summary>
public sealed record Timeline(
    string ShipmentId,
    DateTime? From,
    DateTime? To,
    int BucketMinutes,
    IReadOnlyList<TimelineBand> Bands,
    IReadOnlyList<TimelinePoint> Series);

/// <summary>One 5-minute band. State is no_data, excursion, backfilled, or safe.</summary>
public sealed record TimelineBand(
    DateTime Start,
    DateTime End,
    string State,
    int Readings,
    float? CargoMinC,
    float? CargoMaxC);

/// <summary>One minute that has readings.</summary>
public sealed record TimelinePoint(
    DateTime T,
    float CargoMinC,
    float CargoMaxC,
    double? AmbientC,
    bool DoorOpen,
    bool Buffered);

/// <summary>
/// Builds a shipment's timeline with the rules in contracts/api-draft.md ("Timeline
/// rules"), the same ones web/src/timeline.ts used in the browser, so the chart looks the
/// same either way:
///   - from is departedAt; to is arrivedAt, or now while in transit. Not departed: empty.
///   - Bands are 5 minutes from departure; the last one ends at `to`. Each takes the first
///     state that applies: no_data (no readings), excursion (an excursion overlaps it,
///     ends included), backfilled (every reading came from the truck's buffer), safe.
///   - The series has one point per minute that has a probe temperature: the coolest and
///     warmest probe, average ambient, door open at any reading, all readings buffered.
/// Like the browser version, a reading exactly at `to` is in the series but in no band.
/// </summary>
public static class TimelineBuilder
{
    public const int BucketMinutes = 5;

    public static Timeline Build(
        string shipmentId,
        DateTime? departedAt,
        DateTime? arrivedAt,
        IEnumerable<Excursion> excursions,
        IEnumerable<Reading> readings,
        DateTime now)
    {
        if (departedAt is null)
            return new Timeline(shipmentId, null, null, BucketMinutes, [], []);

        var from = Utc(departedAt.Value);
        var to = arrivedAt is { } a ? Utc(a) : Utc(now);
        var inWindow = readings
            .Where(r => Utc(r.EventTime) >= from && Utc(r.EventTime) <= to)
            .OrderBy(r => Utc(r.EventTime))
            .ToList();

        var spans = excursions
            .Select(e => (Start: Utc(e.StartedAt), End: e.EndedAt is { } end ? Utc(end) : to))
            .ToList();

        return new Timeline(shipmentId, from, to, BucketMinutes,
            Bands(inWindow, spans, from, to), Series(inWindow));
    }

    private static List<TimelineBand> Bands(
        List<Reading> readings, List<(DateTime Start, DateTime End)> excursions,
        DateTime from, DateTime to)
    {
        var bands = new List<TimelineBand>();
        var step = TimeSpan.FromMinutes(BucketMinutes);
        int i = 0;

        for (var start = from; start < to; start += step)
        {
            var end = start + step < to ? start + step : to;
            var inBand = new List<Reading>();
            while (i < readings.Count && Utc(readings[i].EventTime) < end)
                inBand.Add(readings[i++]);

            var temps = inBand.SelectMany(Probes).ToList();
            string state =
                inBand.Count == 0 ? "no_data"
                : excursions.Any(e => e.Start <= end && e.End >= start) ? "excursion"
                : inBand.All(r => r.Buffered) ? "backfilled"
                : "safe";

            bands.Add(new TimelineBand(start, end, state, inBand.Count,
                temps.Count > 0 ? temps.Min() : null,
                temps.Count > 0 ? temps.Max() : null));
        }

        return bands;
    }

    private static List<TimelinePoint> Series(List<Reading> readings)
    {
        var points = new List<TimelinePoint>();

        foreach (var minute in readings.GroupBy(r => Minute(Utc(r.EventTime))).OrderBy(g => g.Key))
        {
            var temps = minute.SelectMany(Probes).ToList();
            if (temps.Count == 0)
                continue; // every probe failed: no temperature to plot

            var ambient = minute.Where(r => r.AmbientTempC is not null)
                .Select(r => (double)r.AmbientTempC!.Value).ToList();

            points.Add(new TimelinePoint(
                minute.Key,
                temps.Min(),
                temps.Max(),
                ambient.Count > 0 ? ambient.Average() : null,
                minute.Any(r => r.DoorOpen),
                minute.All(r => r.Buffered)));
        }

        return points;
    }

    private static IEnumerable<float> Probes(Reading r) =>
        r.CargoTempC.Where(t => t is not null).Select(t => t!.Value);

    private static DateTime Minute(DateTime t) =>
        new(t.Ticks - t.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);

    /// <summary>Npgsql returns timestamptz as UTC; a time without a zone is taken as UTC too.</summary>
    private static DateTime Utc(DateTime t) => t.Kind switch
    {
        DateTimeKind.Utc => t,
        DateTimeKind.Local => t.ToUniversalTime(),
        _ => DateTime.SpecifyKind(t, DateTimeKind.Utc),
    };
}
