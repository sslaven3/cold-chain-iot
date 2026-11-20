namespace Cargo.Ingest;

public static class MqttTopicValidator
{
    public static bool TopicMatchesTruck(
        string topic,
        string truckId)
    {
        string[] parts = topic.Split('/');

        return parts.Length == 5
            && parts[0] == "wvicba"
            && parts[1] == "v1"
            && parts[2] == "trucks"
            && string.Equals(
                parts[3],
                truckId,
                StringComparison.Ordinal)
            && parts[4] is "telemetry" or "events" or "status";
    }
}
