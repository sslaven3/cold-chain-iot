namespace Cargo.Data.Excursions;

/// <summary>
/// Percentage of the expected readings that were stored. Trucks sample every
/// SamplingIntervalSeconds (the simulator's and the ESP32's interval).
/// </summary>
public static class DataCompletenessCalculator
{
    public const double SamplingIntervalSeconds = 10;

    /// <summary>
    /// Completeness over a fixed window, such as an excursion or the whole
    /// shipment: the share of 10-second slots in [from, to] with at least one
    /// reading. Missing data at the start or end of the window counts.
    /// </summary>
    public static double Calculate(
        IEnumerable<TemperatureSample> samples,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        if (to < from)
            return 0;

        var interval = TimeSpan.FromSeconds(SamplingIntervalSeconds);
        long slots = (long)((to - from) / interval) + 1;

        long filled = samples
            .Where(s => s.EventTime >= from && s.EventTime <= to)
            .Select(s => (long)((s.EventTime - from) / interval))
            .Distinct()
            .LongCount();

        return Math.Round(
            Math.Clamp(filled * 100.0 / slots, 0, 100),
            1,
            MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Completeness between the first and last reading only. It can't see
    /// missing data before the first or after the last reading; the processor
    /// uses the windowed overload.
    /// </summary>
    public static double Calculate(
        IEnumerable<TemperatureSample> samples)
    {
        var timestamps = samples
            .Select(s => s.EventTime)
            .Distinct()
            .OrderBy(t => t)
            .ToArray();

        if (timestamps.Length == 0)
            return 0;

        double elapsedSeconds =
            (timestamps[^1] - timestamps[0]).TotalSeconds;

        double expectedReadings =
            elapsedSeconds / SamplingIntervalSeconds + 1;

        double completeness =
            timestamps.Length / expectedReadings * 100;

        return Math.Round(
            Math.Clamp(completeness, 0, 100),
            1,
            MidpointRounding.AwayFromZero);
    }
}
