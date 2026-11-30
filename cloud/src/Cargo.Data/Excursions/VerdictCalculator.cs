using Cargo.Data.Models;

namespace Cargo.Data.Excursions;

public sealed record ShipmentVerdict(string Verdict, string[] FlagTypes);

/// <summary>
/// A shipment's verdict from the processor's current view of its excursions and
/// readings. SENG564 rule: missing data is never reported as "Not Flagged".
///
///   - Not departed yet: Pending.
///   - Excursions found: Flagged, or Flagged + Incomplete when data is missing.
///   - In transit, nothing found yet: Pending. A gap may still be backfilled.
///   - Arrived, nothing found: Not Flagged, or Incomplete / Unable to Verify when
///     data is missing.
///
/// "Missing data" uses the dashboard's No Data bands: 5-minute periods from
/// departure with no temperature reading. A reading whose probes all failed
/// doesn't count, because a probe fault is never a safe reading. While in
/// transit only finished periods count, so the period still in progress
/// can't make a shipment look incomplete.
/// </summary>
public static class VerdictCalculator
{
    public static readonly TimeSpan PeriodLength = TimeSpan.FromMinutes(5);

    public static ShipmentVerdict Calculate(
        IEnumerable<DetectedExcursion> excursions,
        IEnumerable<TemperatureSample> samples,
        DateTimeOffset? departedAt,
        DateTimeOffset? arrivedAt,
        DateTimeOffset now)
    {
        if (departedAt is null)
            return new ShipmentVerdict(Verdicts.Pending, []);

        var flagTypes = excursions
            .Select(e => e.ExcursionType)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

        bool arrived = arrivedAt is not null;
        bool incomplete = HasNoDataPeriod(
            samples,
            departedAt.Value,
            arrivedAt ?? now,
            includeUnfinishedPeriod: arrived);

        string verdict = (flagTypes.Length > 0, incomplete, arrived) switch
        {
            (true, true, _) => Verdicts.FlaggedIncomplete,
            (true, false, _) => Verdicts.Flagged,
            (false, _, false) => Verdicts.Pending,
            (false, true, true) => Verdicts.Incomplete,
            (false, false, true) => Verdicts.NotFlagged,
        };

        return new ShipmentVerdict(verdict, flagTypes);
    }

    /// <summary>
    /// True when some 5-minute period in [from, to), counted from
    /// <paramref name="from"/>, has no reading with a temperature. The last
    /// period may be shorter than 5 minutes; it counts only when
    /// <paramref name="includeUnfinishedPeriod"/> is set.
    /// </summary>
    public static bool HasNoDataPeriod(
        IEnumerable<TemperatureSample> samples,
        DateTimeOffset from,
        DateTimeOffset to,
        bool includeUnfinishedPeriod)
    {
        if (to <= from)
            return false;

        double span = (to - from) / PeriodLength;
        long periods = includeUnfinishedPeriod
            ? (long)Math.Ceiling(span)
            : (long)Math.Floor(span);

        if (periods == 0)
            return false;

        long filled = samples
            .Where(s => s.EventTime >= from && s.EventTime < to)
            .Where(s => s.CargoTempC.Any(t => t is not null))
            .Select(s => (long)((s.EventTime - from) / PeriodLength))
            .Where(p => p < periods)
            .Distinct()
            .LongCount();

        return filled < periods;
    }
}
