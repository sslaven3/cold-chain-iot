using Cargo.Ingest;

namespace Cargo.Tests;

public sealed class TopicIdentityTests
{
    [Theory]
    [InlineData("telemetry")]
    [InlineData("events")]
    [InlineData("status")]
    public void Matching_truck_identity_is_accepted(string kind)
    {
        string topic = $"wvicba/v1/trucks/TRK-01/{kind}";

        Assert.True(
            MqttTopicValidator.TopicMatchesTruck(topic, "TRK-01"));
    }

    [Theory]
    [InlineData("telemetry")]
    [InlineData("events")]
    [InlineData("status")]
    public void Mismatched_truck_identity_is_rejected(string kind)
    {
        string topic = $"wvicba/v1/trucks/TRK-01/{kind}";

        Assert.False(
            MqttTopicValidator.TopicMatchesTruck(topic, "TRK-02"));
    }

    [Theory]
    [InlineData("other/v1/trucks/TRK-01/telemetry")]
    [InlineData("wvicba/v2/trucks/TRK-01/telemetry")]
    [InlineData("wvicba/v1/devices/TRK-01/telemetry")]
    [InlineData("wvicba/v1/trucks/TRK-01")]
    [InlineData("wvicba/v1/trucks/TRK-01/unknown")]
    [InlineData("wvicba/v1/trucks/TRK-01/extra/telemetry")]
    [InlineData("wvicba/v1/trucks/TRK-01/telemetry/")]
    [InlineData("wvicba/v1/trucks//telemetry")]
    public void Malformed_topic_is_rejected(string topic)
    {
        Assert.False(
            MqttTopicValidator.TopicMatchesTruck(topic, "TRK-01"));
    }

    [Fact]
    public void Truck_identity_comparison_is_case_sensitive()
    {
        Assert.False(
            MqttTopicValidator.TopicMatchesTruck(
                "wvicba/v1/trucks/TRK-01/telemetry",
                "trk-01"));
    }
}
