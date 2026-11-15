using Cargo.Data.Excursions;
using Cargo.Data.Models;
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

    public async Task<IReadOnlyList<Reading>> ListAsync(string? truckId, DateTime? from, DateTime? to, int limit, CancellationToken ct)
    {
        const string sql = """
    SELECT
        shipment_id AS ShipmentId,
        NULL::text AS LinkedBy,
        truck_id AS TruckId,
        boot_id AS BootId,
        seq AS Seq,
        event_time AS EventTime,
        sent_time AS SentTime,
        received_at AS ReceivedAt,
        buffered AS Buffered,
        array_to_json(cargo_temp_c)::text AS CargoTempCJson,
        ambient_temp_c AS AmbientTempC,
        humidity_pct AS HumidityPct,
        light_lux AS LightLux,
        shock_g AS ShockG,
        door_open AS DoorOpen,
        lat AS Lat,
        lon AS Lon,
        speed_kph AS SpeedKph,
        heading AS Heading,
        battery_pct AS BatteryPct,
        rssi_dbm AS RssiDbm,
        buffer_depth AS BufferDepth
    FROM readings
    WHERE (CAST(@TruckId AS text) IS NULL OR truck_id = @TruckId)
    AND (CAST(@FromTime AS timestamptz) IS NULL OR event_time >= @FromTime)
    AND (CAST(@ToTime AS timestamptz) IS NULL OR event_time <= @ToTime)
    ORDER BY event_time DESC
    LIMIT @Limit;
    """;

        var parameters = new
        {
            truckId,
            FromTime = from,
            ToTime = to,
            limit
        };

        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<Reading>(new CommandDefinition(sql, parameters:parameters, cancellationToken: ct));

        return rows.AsList();
    }

    public async Task<IReadOnlyList<Reading>> ListByShipmentAsync(string shipmentId, string? truckId, DateTime? from, DateTime? to, int limit, CancellationToken ct)
    {
        const string sql = """
    SELECT
        shipment_id AS ShipmentId,
        linked_by AS LinkedBy,
        truck_id AS TruckId,
        boot_id AS BootId,
        seq AS Seq,
        event_time AS EventTime,
        sent_time AS SentTime,
        received_at AS ReceivedAt,
        buffered AS Buffered,
        array_to_json(cargo_temp_c)::text AS CargoTempCJson,
        ambient_temp_c AS AmbientTempC,
        humidity_pct AS HumidityPct,
        light_lux AS LightLux,
        shock_g AS ShockG,
        door_open AS DoorOpen,
        lat AS Lat,
        lon AS Lon,
        speed_kph AS SpeedKph,
        heading AS Heading,
        battery_pct AS BatteryPct,
        rssi_dbm AS RssiDbm,
        buffer_depth AS BufferDepth
    FROM shipment_readings
    WHERE shipment_id = @ShipmentId
      AND (CAST(@TruckId AS text) IS NULL OR truck_id = @TruckId)
      AND (CAST(@FromTime AS timestamptz) IS NULL OR event_time >= @FromTime)
      AND (CAST(@ToTime AS timestamptz) IS NULL OR event_time <= @ToTime)
    ORDER BY event_time DESC
    LIMIT @Limit;
    """;

        var parameters = new
        {
            ShipmentId = shipmentId,
            TruckId = truckId,
            FromTime = from,
            ToTime = to,
            Limit = limit
        };

        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<Reading>(new CommandDefinition(sql, parameters: parameters, cancellationToken: ct));

        return rows.AsList();
    }


    public async Task<IReadOnlyList<TemperatureSample>>
        ListTemperatureSamplesByShipmentAsync(
            string shipmentId,
            CancellationToken ct)
    {
        const string sql = """
        SELECT
            event_time AS EventTime,
            array_to_json(cargo_temp_c)::text AS CargoTempCJson
        FROM shipment_readings
        WHERE shipment_id = @ShipmentId
        ORDER BY event_time ASC, truck_id, boot_id, seq;
        """;

        await using var conn = await db.OpenConnectionAsync(ct);

        var rows = await conn.QueryAsync<TemperatureSampleRow>(
            new CommandDefinition(
                sql,
                new { ShipmentId = shipmentId },
                cancellationToken: ct));

        return rows.Select(row => new TemperatureSample(
            new DateTimeOffset(
                DateTime.SpecifyKind(row.EventTime, DateTimeKind.Utc)),
            System.Text.Json.JsonSerializer.Deserialize<double?[]>(
                row.CargoTempCJson) ?? []
        )).ToList();
    }

    private sealed class TemperatureSampleRow
    {
        public DateTime EventTime { get; set; }
        public string CargoTempCJson { get; set; } = "[]";
    }

}
