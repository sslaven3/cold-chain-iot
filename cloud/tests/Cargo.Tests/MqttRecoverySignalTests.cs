using Cargo.Ingest;

namespace Cargo.Tests;

public sealed class MqttRecoverySignalTests
{
    [Fact]
    public void New_signal_has_no_pending_request()
    {
        var signal = new MqttRecoverySignal();

        Assert.False(signal.TryConsume());
    }

    [Fact]
    public void Persistence_failure_requests_recovery()
    {
        var signal = new MqttRecoverySignal();

        signal.Request();

        Assert.True(signal.TryConsume());
    }

    [Fact]
    public void Consuming_request_clears_it()
    {
        var signal = new MqttRecoverySignal();

        signal.Request();

        Assert.True(signal.TryConsume());
        Assert.False(signal.TryConsume());
    }

    [Fact]
    public void Multiple_failures_are_coalesced()
    {
        var signal = new MqttRecoverySignal();

        signal.Request();
        signal.Request();
        signal.Request();

        Assert.True(signal.TryConsume());
        Assert.False(signal.TryConsume());
    }

    [Fact]
    public void New_failure_after_consumption_is_not_lost()
    {
        var signal = new MqttRecoverySignal();

        signal.Request();
        Assert.True(signal.TryConsume());

        signal.Request();

        Assert.True(signal.TryConsume());
        Assert.False(signal.TryConsume());
    }
}
