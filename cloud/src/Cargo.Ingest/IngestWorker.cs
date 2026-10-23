using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Formatter;

namespace Cargo.Ingest;

/// <summary>
/// Subscribes to every truck topic and writes readings to TimescaleDB.
///
/// TODO (Oct 28 sprint, Leo), per architecture doc section 2 "Ingest correctness notes":
///   1. Connect with MQTTnet: MQTT v5, CleanStart = false, SessionExpiryInterval set,
///      QoS 1, subscribe to <see cref="MqttOptions.SharedSubscription"/>.
///   2. Turn off auto-acknowledge; ack each message only after its DB transaction commits.
///   3. Validate against contracts/telemetry.schema.json (JsonSchema.Net). Invalid
///      messages go to rejected_messages, never silently dropped.
///   4. Buffer in a Channel&lt;T&gt;; flush every BatchSize messages or FlushIntervalMs.
///   5. INSERT ... SELECT FROM unnest(@arrays) ON CONFLICT DO NOTHING; rows affected vs.
///      batch size gives the duplicate count for ingest_stats.
///   6. After commit: NOTIFY readings_ingested with truck id and event_time range.
///   7. status topic -> connectivity_sessions; events topic -> device_events.
/// </summary>
public sealed class IngestWorker(
    ILogger<IngestWorker> logger,
    IOptions<MqttOptions> mqtt,
    IOptions<IngestOptions> ingest) : BackgroundService
{

    MqttClientFactory mqttFactory = new MqttClientFactory();

    private async void Initialize()
    {
        //var mqttClient = mqttFactory.CreateMqttClient();

        using var mqttClient = mqttFactory.CreateMqttClient();
        var mqttClientOptions = new MqttClientOptionsBuilder().WithTcpServer("broker.hivemq.com").WithProtocolVersion(MqttProtocolVersion.V500).Build();

        // In MQTTv5 the response contains much more information.
        var response = await mqttClient.ConnectAsync(mqttClientOptions, CancellationToken.None);

        Console.WriteLine("The MQTT client is connected.");

        Console.WriteLine(response.ToString());
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "cargo-ingest starting: broker {Host}:{Port}, subscription {Topic}, batch {Batch}/{Interval}ms",
            mqtt.Value.Host, mqtt.Value.Port, mqtt.Value.SharedSubscription,
            ingest.Value.BatchSize, ingest.Value.FlushIntervalMs);

        logger.LogWarning("cargo-ingest is a skeleton: MQTT subscription not implemented yet.");
        await Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => { });
    }
}
