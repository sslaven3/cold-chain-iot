namespace Cargo.Ingest;

public sealed class MqttOptions
{
    public const string Section = "Mqtt";

    public string Host { get; set; } = "mosquitto";
    public int Port { get; set; } = 1883;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    /// <summary>
    /// Client certificate login over TLS (port 8883). When CertFile is set, ingest presents
    /// CertFile/KeyFile (PEM, from scripts/make-mqtt-certs.sh), trusts only CaFile for the
    /// broker, and sends no password: the broker takes the username from the certificate.
    /// Empty: plain MQTT with Username/Password, as before.
    /// </summary>
    public string CaFile { get; set; } = "";
    public string CertFile { get; set; } = "";
    public string KeyFile { get; set; } = "";
    /// <summary>Stable id so the broker keeps the persistent session across restarts.</summary>
    public string ClientId { get; set; } = "cargo-ingest-1";
    public string SharedSubscription { get; set; } = "$share/ingest/wvicba/v1/trucks/+/#";
    public uint SessionExpirySeconds { get; set; } = 86_400;
}

public sealed class IngestOptions
{
    public const string Section = "Ingest";

    /// <summary>Flush when this many messages are buffered...</summary>
    public int BatchSize { get; set; } = 500;
    /// <summary>...or after this long, whichever comes first.</summary>
    public int FlushIntervalMs { get; set; } = 250;
}
