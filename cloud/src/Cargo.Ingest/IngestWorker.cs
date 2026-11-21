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
/// Subscribes to every truck topic and writes readings, device events, and connectivity
/// sessions to TimescaleDB.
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
///   7. Done: events topic -> device_events, status topic -> connectivity_sessions.
/// </summary>
public sealed class IngestWorker(
    ILogger<IngestWorker> logger,
    IOptions<MqttOptions> mqtt,
    IOptions<IngestOptions> ingest,
    ReadingRepository readingRepository,
    DeviceEventRepository deviceEventRepository,
    ConnectivitySessionRepository connectivitySessionRepository,
    TelemetryValidator telemetryValidator,
    DeviceEventValidator deviceEventValidator,
    StatusValidator statusValidator) : BackgroundService
{
    private readonly MqttRecoverySignal recoverySignal = new();
    private static readonly TimeSpan PersistenceRetryDelay = TimeSpan.FromSeconds(5);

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

        var mqttSubscribeOptions = mqttFactory.CreateSubscribeOptionsBuilder()
            .WithTopicFilter(f => f.WithTopic(mqtt.Value.SharedSubscription)
            .WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce))
            .Build();

        mqttClient.DisconnectedAsync += args =>
        {
            if (args.ClientWasConnected && !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("MQTT connection lost ({Reason}); reconnecting", args.Reason);
            }
            return Task.CompletedTask;
        };

        try
        {
            // Supervisor loop: (re)connect whenever the client is down, then subscribe again.
            // The broker can come back without our subscription even when it reports
            // session present (Mosquitto 2.0 doesn't restore $share subscriptions from its
            // persistence file), so subscribing after every connect is required, not optional.
            TimeSpan retryDelay = MinRetryDelay;

            while (!stoppingToken.IsCancellationRequested)
            {
                if (mqttClient.IsConnected &&
                    recoverySignal.TryConsume())
                {
                    logger.LogWarning(
                        "Persistence failure requested MQTT reconnection.");

                    try
                    {
                        await mqttClient.DisconnectAsync();
                    }
                    catch (Exception ex)
                        when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(
                            ex,
                            "MQTT disconnect failed; retrying connection recovery.");

                        recoverySignal.Request();
                    }

                    await Task.Delay(PersistenceRetryDelay, stoppingToken);
                    continue;
                }
                if (!mqttClient.IsConnected)
                {
                    try
                    {
                        await ConnectAndSubscribe(mqttClient, mqttClientOptions, mqttSubscribeOptions, stoppingToken);
                        retryDelay = MinRetryDelay;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning("MQTT connect to {Host}:{Port} failed: {Error}. Retrying in {Delay} s",
                            mqtt.Value.Host, mqtt.Value.Port, ex.Message, retryDelay.TotalSeconds);
                        if (mqttClient.IsConnected)
                        {
                            // Connected but not subscribed: drop the link so the next pass retries both.
                            await mqttClient.DisconnectAsync();
                        }
                        await Task.Delay(retryDelay, stoppingToken);
                        retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, MaxRetryDelay.TotalSeconds));
                        continue;
                    }
                }
                await Task.Delay(ConnectionCheckInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Cargo.Ingest shutting down.");
        }
        finally
        {
            mqttClient.ApplicationMessageReceivedAsync -= ProcessMessage;

            if (mqttClient.IsConnected)
            {
                // A normal disconnect keeps the persistent session (SessionExpiryInterval), so
                // the broker queues readings for us until we're back.
                await mqttClient.DisconnectAsync();
            }
        }
    }

    private static readonly TimeSpan ConnectionCheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private Task ProcessMessage(MqttApplicationMessageReceivedEventArgs message)
    {
        message.AutoAcknowledge = false;

        string topic = message.ApplicationMessage.Topic;

        if (topic.EndsWith("/telemetry", StringComparison.Ordinal))
        {
            return Store<TelemetryMessage>(message, telemetryValidator,
                (reading, ct) => readingRepository.InsertAsync(reading, ct),
                reading => (reading.TruckId, "telemetry", $", seq {reading.Seq}"));
        }

        if (topic.EndsWith("/events", StringComparison.Ordinal))
        {
            return Store<DeviceEventMessage>(message, deviceEventValidator,
                (deviceEvent, ct) => deviceEventRepository.InsertAsync(deviceEvent, ct),
                deviceEvent => (deviceEvent.TruckId, $"{deviceEvent.Type} event", $", seq {deviceEvent.Seq}"));
        }

        if (topic.EndsWith("/status", StringComparison.Ordinal))
        {
            DateTimeOffset receivedAt = DateTimeOffset.UtcNow;
            return Store<StatusMessage>(message, statusValidator,
                (status, ct) => connectivitySessionRepository.ApplyStatusAsync(status, receivedAt, ct),
                status => (status.TruckId, $"{status.State} status", ""));
        }

        // Acknowledge and ignore any other topic (e.g. cmd)
        logger.LogDebug("[Topic Routing] Ignoring unsupported MQTT topic: {Topic}", topic);
        return message.AcknowledgeAsync(CancellationToken.None);
    }

    /// <summary>
    /// Validate, deserialize, and insert one message; ack it once it is stored or known bad.
    /// A failed insert is left unacknowledged so the broker redelivers it.
    /// </summary>
    private async Task Store<T>(
        MqttApplicationMessageReceivedEventArgs message,
        ContractValidator validator,
        Func<T, CancellationToken, Task<int>> insert,
        Func<T, (string TruckId, string Kind, string Detail)> describe) where T : class
    {
        string topic = message.ApplicationMessage.Topic;
        byte[] data = message.ApplicationMessage.Payload.ToArray();

        //Acknowledge and ignore invalid messages
        if (!validator.Validate(data))
        {
            logger.LogWarning("[Fork] Rejected invalid message on topic {Topic}", topic);

            await message.AcknowledgeAsync(CancellationToken.None);
            return;
        }

        logger.LogDebug("Received message on topic: {Topic}", topic);

        T? messageData;
        try
        {
            messageData = JsonSerializer.Deserialize<T>(data, TelemetryJson.Options);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "[Fork] JSON deserialization failed on topic {Topic}", topic);

            await message.AcknowledgeAsync(CancellationToken.None);
            return;
        }

        if (messageData == null)
        {
            logger.LogWarning("[Fork] Deserialized message data was null on topic {Topic}", topic);

            await message.AcknowledgeAsync(CancellationToken.None);
            return;
        }

        (string truckId, string kind, string detail) = describe(messageData);

        if (!MqttTopicValidator.TopicMatchesTruck(topic, truckId))
        {
            logger.LogWarning(
                "Rejected message on topic {Topic}: " +
                "invalid topic or mismatched payload truck ID {TruckId}.",
                topic,
                truckId);

            await message.AcknowledgeAsync(CancellationToken.None);
            return;
        }

        try
        {
            int rowsAffected = await insert(messageData, CancellationToken.None);

            // demo.sh parses "Persisted telemetry for <truck>, seq <n>. Rows affected: <n>".
            logger.LogInformation(
                "Persisted {Kind} for {TruckId}{Detail}. Rows affected: {Rows}",
                kind, truckId, detail, rowsAffected);

            await message.AcknowledgeAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "[Fork] Failed to persist or acknowledge {Kind} for {TruckId}{Detail}",
                kind, truckId, detail);

            // Leave this message unacknowledged. The supervisor will
            // reconnect, allowing the broker to redeliver it.
            recoverySignal.Request();
        }
    }

    private async Task ConnectAndSubscribe(IMqttClient mqttClient, MqttClientOptions mqttClientOptions,
        MqttClientSubscribeOptions subscribeOptions, CancellationToken cancellationToken)
    {
        MqttClientConnectResult response = await mqttClient.ConnectAsync(mqttClientOptions, cancellationToken);
        logger.LogInformation("MQTT connected: {Result}, session present: {SessionPresent}",
            response.ResultCode, response.IsSessionPresent);

        MqttClientSubscribeResult subscribed = await mqttClient.SubscribeAsync(subscribeOptions, cancellationToken);
        foreach (MqttClientSubscribeResultItem item in subscribed.Items)
        {
            if ((int)item.ResultCode > (int)MqttClientSubscribeResultCode.GrantedQoS2)
            {
                throw new InvalidOperationException(
                    $"subscribe to {item.TopicFilter.Topic} refused: {item.ResultCode}");
            }
            logger.LogInformation("MQTT subscribed to {Topic}: {Result}", item.TopicFilter.Topic, item.ResultCode);
        }
    }
}
