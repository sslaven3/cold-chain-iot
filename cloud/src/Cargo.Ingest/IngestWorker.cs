using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Cargo.Data.Models;
using Cargo.Data.Repositories;
using Cargo.Data.Telemetry;
using Humanizer;
using Json.Schema;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Formatter;
using Npgsql.Replication;

namespace Cargo.Ingest;

/// <summary>
/// Subscribes to every truck topic and writes readings to TimescaleDB.
///
/// TODO (Nov 4 demo, Leo), per architecture doc section 2 "Ingest correctness notes":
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
    IOptions<IngestOptions> ingest,
    ReadingRepository readingRepository,
    TelemetryValidator telemetryValidator) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "cargo-ingest starting: broker {Host}:{Port}, subscription {Topic}, batch {Batch}/{Interval}ms",
            mqtt.Value.Host, mqtt.Value.Port, mqtt.Value.SharedSubscription,
            ingest.Value.BatchSize, ingest.Value.FlushIntervalMs);

        MqttClientFactory mqttFactory = new MqttClientFactory();
        using IMqttClient mqttClient = mqttFactory.CreateMqttClient();
        MqttClientOptionsBuilder mqttClientOptionsBuilder = new MqttClientOptionsBuilder()
            .WithProtocolVersion(MqttProtocolVersion.V500)
            .WithTcpServer(mqtt.Value.Host, mqtt.Value.Port)
            .WithClientId(mqtt.Value.ClientId)
            .WithCleanStart(false)
            .WithSessionExpiryInterval(mqtt.Value.SessionExpirySeconds);
        bool useCertificate = !string.IsNullOrEmpty(mqtt.Value.CertFile);
        if (useCertificate)
        {
            // Username only: Mosquitto takes it from the certificate's CN anyway, and Event
            // Grid requires it to match the client's authentication name.
            mqttClientOptionsBuilder
                .WithCredentials(mqtt.Value.Username)
                .WithTlsOptions(MqttTls.ClientCertificateOptions(mqtt.Value));
        }
        else
        {
            mqttClientOptionsBuilder.WithCredentials(mqtt.Value.Username, mqtt.Value.Password);
        }
        MqttClientOptions mqttClientOptions = mqttClientOptionsBuilder.Build();

        mqttClient.ApplicationMessageReceivedAsync += ProcessMessage;

        logger.LogInformation("MQTT username: {Username}, login: {Login}",
                mqtt.Value.Username,
                useCertificate ? $"client certificate {mqtt.Value.CertFile}"
                    : string.IsNullOrEmpty(mqtt.Value.Password) ? "no password" : "password");

        try
        {
            await EstablishConnection(mqttClient, mqttClientOptions, stoppingToken);

            var mqttSubscribeOptions = mqttFactory.CreateSubscribeOptionsBuilder()
                .WithTopicFilter(f => f.WithTopic(mqtt.Value.SharedSubscription)
                .WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce))
                .Build();

            await mqttClient.SubscribeAsync(mqttSubscribeOptions, stoppingToken);

            logger.LogDebug("MQTT client subscribed to topic.");

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Cargo.Ingest shutting down.");
        }
        finally
        {
            mqttClient.ApplicationMessageReceivedAsync -= ProcessMessage;

            // TODO: Graceful MQTT disconnect
        }

        //How do I keep it running until the app terminates?

        //await DisconnectAsync();
        //Dispose();
    }

    private async Task ProcessMessage(MqttApplicationMessageReceivedEventArgs message)
    {
        message.AutoAcknowledge = false;

        string topic = message.ApplicationMessage.Topic;

        //Acknowledge and ignore non-telemetry topics for now
        if (!topic.EndsWith("/telemetry", StringComparison.Ordinal))
        {
            logger.LogDebug("[Topic Routing] Ignoring unsupported MQTT topic: {Topic}", topic);

            await message.AcknowledgeAsync(CancellationToken.None);
            return;
        }

        byte[] telemetryData = message.ApplicationMessage.Payload.ToArray();
        bool isValid = telemetryValidator.Validate(telemetryData);

        //Acknowledge and ignore invalid messages
        if (!isValid)
        {
            logger.LogWarning("[Fork] Rejected invalid telemetry on topic {Topic}", topic);

            await message.AcknowledgeAsync(CancellationToken.None);
            return;
        }

        logger.LogDebug("Received message on topic: {Topic}", topic);

        var payload = message.ApplicationMessage.Payload;
        TelemetryMessage? messageData;

        try
        {
            var reader = new Utf8JsonReader(payload);
            messageData = JsonSerializer.Deserialize<TelemetryMessage>(ref reader, TelemetryJson.Options);
        }
        catch(JsonException ex)
        {
            logger.LogWarning(ex, "[Fork] JSON deserialization failed on topic {Topic}", topic);

            await message.AcknowledgeAsync(CancellationToken.None);

            return;
        }

        if (messageData == null)
        {
            logger.LogWarning($"[Fork] Deserialized message data was null.");

            await message.AcknowledgeAsync(CancellationToken.None);

            return;
        }

        try
        {
            int rowsAffected = await readingRepository.InsertAsync(messageData, CancellationToken.None);

            logger.LogInformation(
                "Persisted telemetry for {TruckId}, seq {Seq}. Rows affected: {Rows}",
                messageData.TruckId,
                messageData.Seq,
                rowsAffected);

            await message.AcknowledgeAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "[Fork] Failed to persist or acknowledge telemetry for {TruckId}, seq {Seq}",
                messageData.TruckId,
                messageData.Seq);

            // No additional acknowledgement here.
        }

    }

    private async Task EstablishConnection(IMqttClient mqttClient, MqttClientOptions mqttClientOptions, CancellationToken cancellationToken)
    {
        var response = await mqttClient.ConnectAsync(mqttClientOptions, cancellationToken);

        Console.WriteLine($"Connection result: {response.ResultCode}");
        Console.WriteLine($"Client connected: {mqttClient.IsConnected}");

        //Console.WriteLine("The MQTT client is connected.");
        //Console.WriteLine(response.ToString());
    }

    private async Task DisconnectAsync()
    {
        //Will figure this out later
    }
}
