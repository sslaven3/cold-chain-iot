using Cargo.Data.Excursions;

namespace Cargo.Tests;

/// <summary>
/// TODO (Nov 25, Leo): unit tests for ExcursionDetector. Cases to cover:
///   - All readings in range: no excursion.
///   - Heat run and freeze run: one excursion each, with the right start, end, and peak.
///   - Reading exactly on a limit (decide and document which side it falls on).
///   - Back in range, then out again: two excursions.
///   - Readings supplied out of arrival order: same result, by event_time.
///   - Null probe value: not treated as in range.
/// </summary>

public class ExcursionDetectorTests
{
    private readonly ExcursionDetector detector = new();

    private static TemperatureSample Sample(
        int minute,
        params double?[] temperatures)
    {
        return new TemperatureSample(
            new DateTimeOffset(
                2026, 11, 14, 12, 0, 0, TimeSpan.Zero)
                .AddMinutes(minute),
            temperatures);
    }

    [Fact]
    public void AllReadingsInRange_NoExcursions()
    {
        var samples = new[]
        {
            Sample(0, 10, 12),
            Sample(1, 15, 16),
            Sample(2, 20, 21)
        };

        var result = detector.Detect(samples, 0, 29.4);

        Assert.Empty(result);
    }

    [Fact]
    public void ConsecutiveHeatReadings_OneExcursion()
    {
        var samples = new[]
        {
            Sample(0, 20),
            Sample(1, 31),
            Sample(2, 33),
            Sample(3, 25)
        };

        var result = detector.Detect(samples, 0, 29.4);

        var excursion = Assert.Single(result);

        Assert.Equal("heat", excursion.ExcursionType);
        Assert.Equal(Sample(1, 31).EventTime,
            excursion.StartedAt);
        Assert.Equal(Sample(2, 33).EventTime,
            excursion.EndedAt);
        Assert.Equal(33, excursion.PeakValue);
    }

    [Fact]
    public void ConsecutiveFreezeReadings_OneExcursion()
    {
        var samples = new[]
        {
            Sample(0, 10),
            Sample(1, -2),
            Sample(2, -4),
            Sample(3, 8)
        };

        var result = detector.Detect(samples, 0, 29.4);

        var excursion = Assert.Single(result);

        Assert.Equal("freeze", excursion.ExcursionType);
        Assert.Equal(-4, excursion.PeakValue);
    }

    [Fact]
    public void MultipleHeatRuns_SeparateExcursions()
    {
        var samples = new[]
        {
            Sample(0, 31),
            Sample(1, 33),
            Sample(2, 20),
            Sample(3, 32),
            Sample(4, 34)
        };

        var result = detector.Detect(samples, 0, 29.4);

        Assert.Equal(2, result.Count);
        Assert.Equal(33, result[0].PeakValue);
        Assert.Equal(34, result[1].PeakValue);
    }

    [Fact]
    public void ReadingsExactlyOnLimits_NoExcursions()
    {
        var samples = new[]
        {
        Sample(0, 0),
        Sample(1, 29.4),
        Sample(2, 15)
    };

        var result = detector.Detect(samples, 0, 29.4);

        Assert.Empty(result);
    }

    [Fact]
    public void OutOfOrderReadings_ProduceSameExcursion()
    {
        var ordered = new[]
        {
        Sample(0, 20),
        Sample(1, 31),
        Sample(2, 33),
        Sample(3, 25)
    };

        var shuffled = new[]
        {
        ordered[3],
        ordered[1],
        ordered[0],
        ordered[2]
    };

        var expected = detector.Detect(ordered, 0, 29.4);
        var actual = detector.Detect(shuffled, 0, 29.4);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NullProbe_DoesNotCountAsSafe()
    {
        var samples = new[]
        {
        Sample(0, 31),
        Sample(1, (double?)null),
        Sample(2, 32)
    };

        var result = detector.Detect(samples, 0, 29.4);

        Assert.Equal(2, result.Count);
        Assert.All(result, e => Assert.Equal("heat", e.ExcursionType));

        Assert.Equal(Sample(0, 31).EventTime, result[0].StartedAt);
        Assert.Equal(Sample(2, 32).EventTime, result[1].StartedAt);
    }
}

