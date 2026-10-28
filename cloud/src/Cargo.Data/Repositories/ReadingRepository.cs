using Cargo.Data.Telemetry;
using Dapper;
using Npgsql;

namespace Cargo.Data.Repositories;

public sealed class ReadingRepository(NpgsqlDataSource db)
{
    public async Task<int> InsertAsync(TelemetryMessage reading, CancellationToken ct)
    {
        const string sql = """
    INSERT INTO readings (
        truck_id,
        boot_id,
        seq,
        event_time,
        sent_time,
        buffered,
        shipment_id,
        cargo_temp_c,
        ambient_temp_c,
        humidity_pct,
        light_lux,
        shock_g,
        door_open,
        lat,
        lon,
        speed_kph,
        heading,
        battery_pct,
        rssi_dbm,
        buffer_depth
    )
    VALUES (
        @TruckId,
        @BootId,
        @Seq,
        @EventTime,
        @SentTime,
        @Buffered,
        @ShipmentId,
        @CargoTempC,
        @AmbientTempC,
        @HumidityPct,
        @LightLux,
        @ShockG,
        @DoorOpen,
        @Lat,
        @Lon,
        @SpeedKph,
        @Heading,
        @BatteryPct,
        @RssiDbm,
        @BufferDepth
    )
    ON CONFLICT DO NOTHING;
    """;

        var parameters = new
        {
            reading.TruckId,
            reading.BootId,
            reading.Seq,
            reading.EventTime,
            reading.SentTime,
            reading.Buffered,
            reading.ShipmentId,
            CargoTempC = reading.CargoTempC
            .Select(temp => (float?)temp)
            .ToArray(),
            AmbientTempC = (float?)reading.AmbientTempC,
            HumidityPct = (float?)reading.HumidityPct,
            LightLux = (float?)reading.LightLux,
            ShockG = (float?)reading.ShockG,
            reading.DoorOpen,
            SpeedKph = (float?)reading.Gps.SpeedKph,
            Heading = (float?)reading.Gps.Heading,
            BatteryPct = (float?)reading.BatteryPct,
            RssiDbm = (float?)reading.RssiDbm,
            BufferDepth = reading.BufferDepth,
            Lat = reading.Gps.Lat,
            Lon = reading.Gps.Lon
        };

        await using var conn = await db.OpenConnectionAsync(ct);

        return await conn.ExecuteAsync(new CommandDefinition(sql, parameters: parameters, cancellationToken: ct));
    }
}
