using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Npgsql;

namespace Cargo.Api.Hubs;

/// <summary>
/// Bridges Postgres NOTIFY (V009 triggers) to SignalR. One dedicated connection LISTENs on
/// the live_* channels; notifications are gathered for BatchWindow, de-duplicated, and sent
/// to every client of LiveHub as:
///   "readings"  { truckIds: string[] }
///   "alerts"    { alerts: [{ alertId, shipmentId, truckId, action }] }
///   "shipments" { shipmentIds: string[] }
/// If the connection drops, it reconnects with backoff. The dashboard also polls, so a
/// missed event only means waiting for the next poll.
/// </summary>
public sealed class LiveRelay(
    NpgsqlDataSource db,
    IHubContext<LiveHub> hub,
    ILogger<LiveRelay> logger) : BackgroundService
{
    public static readonly string[] Channels = ["live_readings", "live_alerts", "live_shipments"];

    /// <summary>How long notifications are gathered before one batch goes out.</summary>
    public static readonly TimeSpan BatchWindow = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    // Bounded so a stalled sender can't grow memory without limit; old events are dropped
    // first, and the dashboard's polling covers anything dropped.
    private readonly Channel<(string Channel, string Payload)> queue =
        Channel.CreateBounded<(string, string)>(new BoundedChannelOptions(10_000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var forward = ForwardAsync(stoppingToken);
        await ListenAsync(stoppingToken);
        queue.Writer.TryComplete();
        await forward;
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(1);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var conn = await db.OpenConnectionAsync(ct);
                conn.Notification += (_, e) => queue.Writer.TryWrite((e.Channel, e.Payload));

                foreach (var channel in Channels)
                {
                    await using var listen = new NpgsqlCommand($"LISTEN {channel}", conn);
                    await listen.ExecuteNonQueryAsync(ct);
                }

                logger.LogInformation("Live relay listening on {Channels}.", string.Join(", ", Channels));
                backoff = TimeSpan.FromSeconds(1);

                while (!ct.IsCancellationRequested)
                {
                    // A quiet period ends with a round trip, so a dead connection is noticed.
                    if (!await conn.WaitAsync(IdleCheck, ct))
                    {
                        await using var ping = new NpgsqlCommand("SELECT 1", conn);
                        await ping.ExecuteScalarAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Live relay lost its database connection. Retrying in {Delay}.", backoff);
                try { await Task.Delay(backoff, ct); }
                catch (OperationCanceledException) { break; }
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
            }
        }
    }

    private async Task ForwardAsync(CancellationToken ct)
    {
        try
        {
            while (await queue.Reader.WaitToReadAsync(ct))
            {
                await Task.Delay(BatchWindow, ct);

                var trucks = new SortedSet<string>(StringComparer.Ordinal);
                var shipments = new SortedSet<string>(StringComparer.Ordinal);
                var alerts = new List<JsonElement>();

                while (queue.Reader.TryRead(out var n))
                {
                    try
                    {
                        using var json = JsonDocument.Parse(n.Payload);
                        var root = json.RootElement;
                        switch (n.Channel)
                        {
                            case "live_readings":
                                trucks.Add(root.GetProperty("truckId").GetString()!);
                                break;
                            case "live_shipments":
                                shipments.Add(root.GetProperty("shipmentId").GetString()!);
                                break;
                            case "live_alerts":
                                alerts.Add(root.Clone());
                                break;
                        }
                    }
                    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
                    {
                        logger.LogWarning(ex, "Ignoring a malformed {Channel} notification.", n.Channel);
                    }
                }

                await SendAsync("readings", new { truckIds = trucks }, trucks.Count, ct);
                await SendAsync("shipments", new { shipmentIds = shipments }, shipments.Count, ct);
                await SendAsync("alerts", new { alerts }, alerts.Count, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task SendAsync(string method, object payload, int count, CancellationToken ct)
    {
        if (count == 0)
            return;

        try
        {
            await hub.Clients.All.SendAsync(method, payload, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Couldn't send live {Method} to clients.", method);
        }
    }
}
