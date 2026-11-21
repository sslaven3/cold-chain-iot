namespace Cargo.Ingest;

/// <summary>
/// Coalesces persistence-failure notifications into a single
/// recovery request for the MQTT connection supervisor.
/// </summary>
public sealed class MqttRecoverySignal
{
    private int requested;

    public void Request()
    {
        Interlocked.Exchange(ref requested, 1);
    }

    public bool TryConsume()
    {
        return Interlocked.Exchange(ref requested, 0) == 1;
    }
}
