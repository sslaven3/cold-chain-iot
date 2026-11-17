namespace Cargo.Data.Excursions;

public static class DataCompletenessCalculator
{
    public const double SamplingIntervalSeconds = 10;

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
