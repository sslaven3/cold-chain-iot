namespace Cargo.Data.Excursions;

/// <summary>
/// TODO (Nov 18, Leo): the excursion rule as plain code with no database access, so it can
/// be unit tested. It lives in Cargo.Data because Cargo.Ingest, Cargo.Processor, and
/// Cargo.Tests can all reach it. Where it runs is still open (decision due Nov 11, doc
/// section 13). Move it if you prefer.
///
/// Rule, from docs/architecture-and-plan.md section 5:
///   - Cargo temperature above the heat limit or below the freeze limit.
///   - A run of consecutive out-of-range readings is one excursion.
///   - Order by event_time, never arrival, so buffered readings are checked the same way.
///   - A null probe value is a probe fault, never a safe reading.
/// Minimum-duration limits and degree-minutes are stretch. The TODO in ProcessorWorker.cs
/// predates the scope reduction, so section 5 wins where they differ.
/// </summary>

public sealed record TemperatureSample(
    DateTimeOffset EventTime,
    double?[] CargoTempC,
    bool Buffered = false,
    DateTimeOffset? ReceivedAt = null);

public sealed record DetectedExcursion(
    string ExcursionType,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    DateTimeOffset LastObservedAt,
    double PeakValue,
    bool StartedBuffered = false);

public sealed class ExcursionDetector
{
    public IReadOnlyList<DetectedExcursion> Detect(
        IEnumerable<TemperatureSample> samples,
        double minTempC,
        double maxTempC)
    {
        if (minTempC >= maxTempC)
            throw new ArgumentException(
                "Minimum temperature must be below maximum temperature.");

        var ordered = samples.OrderBy(s => s.EventTime).ToList();
        var excursions = new List<DetectedExcursion>();

        DetectType(
            ordered,
            "heat",
            temp => temp > maxTempC,
            Math.Max,
            excursions);

        DetectType(
            ordered,
            "freeze",
            temp => temp < minTempC,
            Math.Min,
            excursions);

        return excursions
            .OrderBy(e => e.StartedAt)
            .ThenBy(e => e.ExcursionType)
            .ToList();
    }


    private static void DetectType(
        IReadOnlyList<TemperatureSample> samples,
        string type,
        Func<double, bool> isViolation,
        Func<double, double, double> selectPeak,
        List<DetectedExcursion> results)
    {
        DateTimeOffset? start = null;
        DateTimeOffset lastViolation = default;
        double peak = 0;
        bool startedBuffered = false;

        var maxGap = TimeSpan.FromMinutes(1);

        void CloseExcursion()
        {
            if (start is null)
                return;

            results.Add(new DetectedExcursion(
                type,
                start.Value,
                lastViolation,
                lastViolation,
                peak,
                startedBuffered));

            start = null;
        }

        foreach (var sample in samples)
        {
            var validTemperatures = sample.CargoTempC
                .Where(t => t.HasValue)
                .Select(t => t!.Value)
                .ToArray();

            // Missing data is not evidence of recovery.
            if (validTemperatures.Length == 0)
                continue;

            // Split excursions when the observation gap
            // exceeds one minute.
            if (start.HasValue &&
                sample.EventTime - lastViolation > maxGap)
            {
                CloseExcursion();
            }

            var violatingTemperatures = validTemperatures
                .Where(isViolation)
                .ToArray();

            if (violatingTemperatures.Length > 0)
            {
                double samplePeak =
                    violatingTemperatures.Aggregate(selectPeak);

                if (start is null)
                {
                    start = sample.EventTime;
                    peak = samplePeak;
                    startedBuffered = sample.Buffered;
                }
                else
                {
                    peak = selectPeak(peak, samplePeak);
                }

                lastViolation = sample.EventTime;
            }
            else if (validTemperatures.Length ==
                     sample.CargoTempC.Length)
            {
                CloseExcursion();
            }

            // If some probes are missing and the remaining
            // probes show no violation, recovery is uncertain.
        }

        if (start.HasValue)
        {
            results.Add(new DetectedExcursion(
                type,
                start.Value,
                null,
                lastViolation,
                peak,
                startedBuffered));
        }
    }

}

