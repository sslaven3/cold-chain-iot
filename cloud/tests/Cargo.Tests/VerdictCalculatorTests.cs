using Cargo.Data.Excursions;
using Cargo.Data.Models;

namespace Cargo.Tests;

public sealed class VerdictCalculatorTests
{
    private static readonly DateTimeOffset Departed =
        new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    // One reading every 10 s for the first `minutes` minutes after departure,
    // except during [gapFrom, gapTo) minutes.
    private static List<TemperatureSample> Readings(
        int minutes,
        int gapFrom = -1,
        int gapTo = -1,
        double?[]? temps = null)
    {
        var samples = new List<TemperatureSample>();

        for (int s = 0; s < minutes * 60; s += 10)
        {
            if (s >= gapFrom * 60 && s < gapTo * 60)
                continue;

            samples.Add(new TemperatureSample(
                Departed.AddSeconds(s), temps ?? [4.0]));
        }

        return samples;
    }

    private static DetectedExcursion Excursion(string type) =>
        new(type, Departed.AddMinutes(10), null, Departed.AddMinutes(12), 32);

    [Fact]
    public void NotDeparted_IsPending()
    {
        var result = VerdictCalculator.Calculate(
            [], [], null, null, Departed);

        Assert.Equal(Verdicts.Pending, result.Verdict);
        Assert.Empty(result.FlagTypes);
    }

    [Fact]
    public void Arrived_CompleteAndNoExcursions_IsNotFlagged()
    {
        var result = VerdictCalculator.Calculate(
            [], Readings(60), Departed, Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(Verdicts.NotFlagged, result.Verdict);
        Assert.Empty(result.FlagTypes);
    }

    [Fact]
    public void Arrived_WithNoReadings_IsIncomplete()
    {
        var result = VerdictCalculator.Calculate(
            [], [], Departed, Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(Verdicts.Incomplete, result.Verdict);
    }

    [Fact]
    public void Arrived_WithFiveMinuteGap_IsIncomplete()
    {
        var result = VerdictCalculator.Calculate(
            [], Readings(60, gapFrom: 20, gapTo: 25), Departed,
            Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(Verdicts.Incomplete, result.Verdict);
    }

    [Fact]
    public void Arrived_ShortGapInsideOnePeriod_IsNotFlagged()
    {
        // Three missing minutes leave readings in every 5-minute period.
        var result = VerdictCalculator.Calculate(
            [], Readings(60, gapFrom: 21, gapTo: 24), Departed,
            Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(Verdicts.NotFlagged, result.Verdict);
    }

    [Fact]
    public void Arrived_SilentAfterLastReading_IsIncomplete()
    {
        // Readings stop 10 minutes before arrival.
        var result = VerdictCalculator.Calculate(
            [], Readings(50), Departed, Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(Verdicts.Incomplete, result.Verdict);
    }

    [Fact]
    public void ProbeFaultReadings_CountAsMissing()
    {
        var samples = Readings(60, gapFrom: 20, gapTo: 25);
        samples.AddRange(Readings(25, temps: [null, null])
            .Where(s => s.EventTime >= Departed.AddMinutes(20)));

        var result = VerdictCalculator.Calculate(
            [], samples, Departed, Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(Verdicts.Incomplete, result.Verdict);
    }

    [Fact]
    public void Excursion_WithCompleteData_IsFlagged()
    {
        var result = VerdictCalculator.Calculate(
            [Excursion(ExcursionTypes.Heat)], Readings(60), Departed,
            Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(Verdicts.Flagged, result.Verdict);
        Assert.Equal([ExcursionTypes.Heat], result.FlagTypes);
    }

    [Fact]
    public void Excursion_WithGap_IsFlaggedIncomplete()
    {
        var result = VerdictCalculator.Calculate(
            [Excursion(ExcursionTypes.Heat)], Readings(60, gapFrom: 30, gapTo: 40),
            Departed, Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(Verdicts.FlaggedIncomplete, result.Verdict);
    }

    [Fact]
    public void FlagTypes_AreDistinctAndSorted()
    {
        var result = VerdictCalculator.Calculate(
            [
                Excursion(ExcursionTypes.Heat),
                Excursion(ExcursionTypes.Freeze),
                Excursion(ExcursionTypes.Heat),
            ],
            Readings(60), Departed, Departed.AddMinutes(60), Departed.AddDays(1));

        Assert.Equal(
            [ExcursionTypes.Freeze, ExcursionTypes.Heat], result.FlagTypes);
    }

    [Fact]
    public void InTransit_NothingFound_IsPendingEvenWithGap()
    {
        // The gap may still be backfilled when the truck reconnects.
        var result = VerdictCalculator.Calculate(
            [], Readings(60, gapFrom: 20, gapTo: 40), Departed, null,
            Departed.AddMinutes(60));

        Assert.Equal(Verdicts.Pending, result.Verdict);
    }

    [Fact]
    public void InTransit_Excursion_IsFlagged()
    {
        var result = VerdictCalculator.Calculate(
            [Excursion(ExcursionTypes.Heat)], Readings(60), Departed, null,
            Departed.AddMinutes(60));

        Assert.Equal(Verdicts.Flagged, result.Verdict);
    }

    [Fact]
    public void InTransit_UnfinishedPeriodWithoutReadings_IsNotAGap()
    {
        // Now is 2 minutes into a period whose readings haven't arrived yet.
        var result = VerdictCalculator.Calculate(
            [Excursion(ExcursionTypes.Heat)], Readings(60), Departed, null,
            Departed.AddMinutes(62));

        Assert.Equal(Verdicts.Flagged, result.Verdict);
    }

    [Fact]
    public void InTransit_ExcursionDuringOutage_IsFlaggedIncomplete()
    {
        var result = VerdictCalculator.Calculate(
            [Excursion(ExcursionTypes.Heat)], Readings(60, gapFrom: 20, gapTo: 40),
            Departed, null, Departed.AddMinutes(60));

        Assert.Equal(Verdicts.FlaggedIncomplete, result.Verdict);
    }
}
