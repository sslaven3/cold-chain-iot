
using Cargo.Data.Excursions;

namespace Cargo.Tests;

public sealed class DataCompletenessCalculatorTests
{
    private static TemperatureSample Sample(int seconds)
    {
        return new TemperatureSample(
            new DateTimeOffset(
                2026, 11, 16, 12, 0, 0, TimeSpan.Zero)
                .AddSeconds(seconds),
            [20.0]);
    }

    [Fact]
    public void CompleteSequence_Returns100Percent()
    {
        var samples = new[]
        {
            Sample(0),
            Sample(10),
            Sample(20),
            Sample(30)
        };

        Assert.Equal(
            100.0,
            DataCompletenessCalculator.Calculate(samples));
    }

    [Fact]
    public void MissingReadings_ReducesCompleteness()
    {
        var samples = new[]
        {
            Sample(0),
            Sample(10),
            Sample(30)
        };

        Assert.Equal(
            75.0,
            DataCompletenessCalculator.Calculate(samples));
    }

    [Fact]
    public void EmptySequence_ReturnsZero()
    {
        Assert.Equal(
            0.0,
            DataCompletenessCalculator.Calculate([]));
    }

    [Fact]
    public void SingleReading_Returns100Percent()
    {
        Assert.Equal(
            100.0,
            DataCompletenessCalculator.Calculate([Sample(0)]));
    }

    [Fact]
    public void OutOfOrderReadings_ProduceSameResult()
    {
        var samples = new[]
        {
            Sample(30),
            Sample(0),
            Sample(10)
        };

        Assert.Equal(
            75.0,
            DataCompletenessCalculator.Calculate(samples));
    }

    [Fact]
    public void DuplicateTimestamps_DoNotInflateCompleteness()
    {
        var samples = new[]
        {
            Sample(0),
            Sample(10),
            Sample(10),
            Sample(30)
        };

        Assert.Equal(
            75.0,
            DataCompletenessCalculator.Calculate(samples));
    }
}
