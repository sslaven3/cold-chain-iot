using Cargo.Data.Telemetry;
using Dapper;
using Npgsql;

namespace Cargo.Data.Repositories;

/// <summary>Truck device events (door, shock, boot, power) from the events topic.</summary>
public sealed class DeviceEventRepository(NpgsqlDataSource db)
{
    /// <summary>
    /// Stores one event. Returns 0 for a redelivery: (truck_id, boot_id, seq) is the
    /// primary key, so a QoS 1 duplicate is a no-op, like readings.
    /// </summary>
    public async Task<int> InsertAsync(DeviceEventMessage deviceEvent, CancellationToken ct)
    {
        const string sql = """
            INSERT INTO device_events (
                truck_id, boot_id, seq, event_time, sent_time, buffered,
                shipment_id, event_type, value, detail
            )
            VALUES (
                @TruckId, @BootId, @Seq, @EventTime, @SentTime, @Buffered,
                @ShipmentId, @EventType, @Value, @Detail
            )
            ON CONFLICT DO NOTHING;
            """;

        var parameters = new
        {
            deviceEvent.TruckId,
            deviceEvent.BootId,
            deviceEvent.Seq,
            EventTime = deviceEvent.EventTime.ToUniversalTime(),
            SentTime = deviceEvent.SentTime.ToUniversalTime(),
            deviceEvent.Buffered,
            deviceEvent.ShipmentId,
            EventType = deviceEvent.Type,
            Value = (float?)deviceEvent.Value,
            deviceEvent.Detail,
        };

        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: ct));
    }
}
