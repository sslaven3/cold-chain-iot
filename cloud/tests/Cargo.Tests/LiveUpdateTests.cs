using System.Collections.Concurrent;
using System.Text.Json;
using Cargo.Api.Hubs;
using Dapper;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Npgsql;

namespace Cargo.Tests;

/// <summary>
/// The V009 NOTIFY triggers, and LiveRelay forwarding them to SignalR clients of /hubs/live.
/// </summary>
[Trait("Category", "Integration")]
public sealed class LiveUpdateTests(SeededDatabase db)
    : IClassFixture<SeededDatabase>
{
    [Fact]
    public async Task Triggers_NotifyOnlyForChangesTheDashboardShows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var listener = new NpgsqlConnection(db.ConnectionString);
        await listener.OpenAsync(ct);
        var received = new ConcurrentQueue<(string Channel, JsonElement Payload)>();
        listener.Notification += (_, e) =>
            received.Enqueue((e.Channel, JsonDocument.Parse(e.Payload).RootElement.Clone()));
        foreach (var channel in LiveRelay.Channels)
            await listener.ExecuteAsync($"LISTEN {channel}");

        var truck = $"TST-LIVE-{Guid.NewGuid():N}"[..20];
        var shipment = $"LIVE-{Guid.NewGuid():N}"[..16];
        var ids = new { Truck = truck, Shipment = shipment };
        // Separate commands, so separate transactions: Postgres delivers an identical
        // NOTIFY only once per transaction, which is what de-duplicates reading batches.
        await db.Connection.ExecuteAsync(
            """
            INSERT INTO trucks (truck_id, carrier_id) VALUES (@Truck, 'ridge-freight');
            INSERT INTO shipments (shipment_id, batch_id, beer_name, brewer, container_type,
                                   profile_id, carrier_id, truck_id, origin_name, destination_name)
            VALUES (@Shipment, 'b', 'Live Lager', 'Test', 'can', 'can-std', 'ridge-freight',
                    @Truck, 'A', 'B');
            """, ids);
        // Two readings in one statement: one notification for the truck.
        await db.Connection.ExecuteAsync(
            """
            INSERT INTO readings (truck_id, boot_id, seq, event_time, sent_time, buffered,
                                  cargo_temp_c, door_open)
            VALUES (@Truck, 'b1', 1, now(), now(), false, '{4.0}', false),
                   (@Truck, 'b1', 2, now(), now(), false, '{4.1}', false);
            """, ids);
        // Not shown on the dashboard: no notification.
        await db.Connection.ExecuteAsync(
            "UPDATE shipments SET lifecycle_changed_at = now() WHERE shipment_id = @Shipment;", ids);
        await db.Connection.ExecuteAsync(
            "UPDATE shipments SET verdict = 'Flagged', flag_types = '{heat}' WHERE shipment_id = @Shipment;", ids);
        var alertId = await db.Connection.ExecuteScalarAsync<long>(
            """
            INSERT INTO alerts (shipment_id, truck_id, alert_type, severity, message)
            VALUES (@Shipment, @Truck, 'offline', 'info', 'test') RETURNING id;
            """,
            new { Truck = truck, Shipment = shipment });
        await db.Connection.ExecuteAsync(
            "UPDATE alerts SET acknowledged_at = now(), acknowledged_by = 'qc' WHERE id = @Id;",
            new { Id = alertId });

        // Drain what arrived (notifications are delivered on the listener's next round trip).
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && received.Count(n => n.Channel == "live_alerts") < 2)
            await listener.WaitAsync(TimeSpan.FromMilliseconds(200), ct);

        var mine = received.Where(n =>
                (n.Payload.TryGetProperty("truckId", out var t) && t.GetString() == truck) ||
                (n.Payload.TryGetProperty("shipmentId", out var s) && s.GetString() == shipment))
            .ToList();

        Assert.Single(mine, n => n.Channel == "live_readings");
        // Inserted, then its verdict changed; the lifecycle_changed_at update sent nothing.
        Assert.Equal(2, mine.Count(n => n.Channel == "live_shipments"));
        Assert.Equal(
            ["raised", "acknowledged"],
            mine.Where(n => n.Channel == "live_alerts")
                .Select(n => n.Payload.GetProperty("action").GetString()!).ToArray());
    }

    [Fact]
    public async Task Relay_PushesNewAlertsToSignalRClients()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new CargoApiFactory(db.ConnectionString);
        using var _ = factory.CreateClient(); // starts the server and LiveRelay

        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/live"), o =>
            {
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
            })
            .Build();

        var alertIds = new ConcurrentBag<long>();
        hub.On<JsonElement>("alerts", payload =>
        {
            foreach (var a in payload.GetProperty("alerts").EnumerateArray())
                alertIds.Add(a.GetProperty("alertId").GetInt64());
        });
        await hub.StartAsync(ct);

        // The relay may still be connecting, so raise alerts until one comes through.
        var raised = new List<long>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline && !raised.Any(alertIds.Contains))
        {
            raised.Add(await db.Connection.ExecuteScalarAsync<long>(
                """
                INSERT INTO alerts (shipment_id, truck_id, alert_type, severity, message)
                VALUES ('SHIP-0005', 'TRK-07', 'offline', 'info', 'live relay test') RETURNING id;
                """));
            await Task.Delay(1000, ct);
        }

        await hub.DisposeAsync();
        Assert.Contains(raised, alertIds.Contains);
    }
}
