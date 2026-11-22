using Cargo.Data.Excursions;
using Cargo.Data.Models;
using Dapper;
using Npgsql;

namespace Cargo.Data.Repositories;

/// <summary>
/// TODO (Nov 18, Leo): list and get-by-id queries for shipments. Take NpgsqlDataSource in
/// the constructor, as TruckRepository does. web/mocks/export.sql has reference SQL for
/// every response. Shipment data comes from the V003 views.
/// </summary>

public sealed class ShipmentRepository(NpgsqlDataSource db)
{
    public async Task<IReadOnlyList<ShipmentSummary>> ListAsync(
        CancellationToken ct)
    {
        const string sql = """
            SELECT
                s.shipment_id AS ShipmentId,
                s.batch_id AS BatchId,
                s.beer_name AS BeerName,
                s.brewer AS Brewer,
                s.container_type AS ContainerType,
                s.carrier_id AS CarrierId,
                c.name AS CarrierName,
                s.truck_id AS TruckId,
                t.refrigerated AS Refrigerated,
                s.origin_name AS OriginName,
                s.origin_zip AS OriginZip,
                s.origin_lat AS OriginLat,
                s.origin_lon AS OriginLon,
                s.destination_name AS DestinationName,
                s.destination_zip AS DestinationZip,
                s.destination_lat AS DestinationLat,
                s.destination_lon AS DestinationLon,
                s.departed_at AS DepartedAt,
                s.arrived_at AS ArrivedAt,
                CASE
                    WHEN s.departed_at IS NULL THEN 'scheduled'
                    WHEN s.arrived_at IS NULL THEN 'in_transit'
                    ELSE 'arrived'
                END AS Status,
                s.verdict AS Verdict,
                array_to_json(s.flag_types)::text AS FlagTypesJson,
                s.verdict_updated_at AS VerdictUpdatedAt,
                s.review_outcome AS ReviewOutcome,
                (SELECT count(*)::int FROM excursions e
                 WHERE e.shipment_id = s.shipment_id) AS ExcursionCount
            FROM shipments s
            JOIN carriers c ON c.carrier_id = s.carrier_id
            JOIN trucks t ON t.truck_id = s.truck_id
            ORDER BY s.departed_at DESC NULLS FIRST, s.shipment_id;
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        var rows = await conn.QueryAsync<ShipmentRow>(
            new CommandDefinition(sql, cancellationToken: ct));

        return rows.Select(MapSummary).ToList();
    }

    private static ShipmentSummary MapSummary(ShipmentRow row)
    {
        return new ShipmentSummary(
            row.ShipmentId,
            row.BatchId,
            row.BeerName,
            row.Brewer,
            row.ContainerType,
            row.CarrierId,
            row.CarrierName,
            row.TruckId,
            row.Refrigerated,
            new Place(
                row.OriginName,
                row.OriginZip,
                row.OriginLat,
                row.OriginLon),
            new Place(
                row.DestinationName,
                row.DestinationZip,
                row.DestinationLat,
                row.DestinationLon),
            row.DepartedAt,
            row.ArrivedAt,
            row.Status,
            row.Verdict,
            System.Text.Json.JsonSerializer.Deserialize<string[]>(
                row.FlagTypesJson) ?? [],
            row.VerdictUpdatedAt,
            row.ReviewOutcome,
            row.ExcursionCount);
    }

    private sealed class ShipmentRow
    {
        public string ShipmentId { get; set; } = "";
        public string BatchId { get; set; } = "";
        public string BeerName { get; set; } = "";
        public string Brewer { get; set; } = "";
        public string ContainerType { get; set; } = "";
        public string CarrierId { get; set; } = "";
        public string CarrierName { get; set; } = "";
        public string TruckId { get; set; } = "";
        public bool Refrigerated { get; set; }
        public string OriginName { get; set; } = "";
        public string? OriginZip { get; set; }
        public double? OriginLat { get; set; }
        public double? OriginLon { get; set; }
        public string DestinationName { get; set; } = "";
        public string? DestinationZip { get; set; }
        public double? DestinationLat { get; set; }
        public double? DestinationLon { get; set; }
        public DateTime? DepartedAt { get; set; }
        public DateTime? ArrivedAt { get; set; }
        public string Status { get; set; } = "";
        public string Verdict { get; set; } = "";
        public string FlagTypesJson { get; set; } = "[]";
        public DateTime? VerdictUpdatedAt { get; set; }
        public string? ReviewOutcome { get; set; }
        public int ExcursionCount { get; set; }
    }


    public async Task<ShipmentDetail?> GetByIdAsync(
        string shipmentId,
        CancellationToken ct)
    {
        const string sql = """
        SELECT
            s.shipment_id AS ShipmentId,
            s.batch_id AS BatchId,
            s.beer_name AS BeerName,
            s.brewer AS Brewer,
            s.container_type AS ContainerType,
            s.carrier_id AS CarrierId,
            c.name AS CarrierName,
            s.truck_id AS TruckId,
            t.refrigerated AS Refrigerated,
            s.origin_name AS OriginName,
            s.origin_zip AS OriginZip,
            s.origin_lat AS OriginLat,
            s.origin_lon AS OriginLon,
            s.destination_name AS DestinationName,
            s.destination_zip AS DestinationZip,
            s.destination_lat AS DestinationLat,
            s.destination_lon AS DestinationLon,
            s.departed_at AS DepartedAt,
            s.arrived_at AS ArrivedAt,
            CASE
                WHEN s.departed_at IS NULL THEN 'scheduled'
                WHEN s.arrived_at IS NULL THEN 'in_transit'
                ELSE 'arrived'
            END AS Status,
            s.verdict AS Verdict,
            array_to_json(s.flag_types)::text AS FlagTypesJson,
            s.verdict_updated_at AS VerdictUpdatedAt,
            s.review_outcome AS ReviewOutcome,
            (SELECT count(*)::int FROM excursions e
             WHERE e.shipment_id = s.shipment_id) AS ExcursionCount
        FROM shipments s
        JOIN carriers c ON c.carrier_id = s.carrier_id
        JOIN trucks t ON t.truck_id = s.truck_id
        WHERE s.shipment_id = @ShipmentId;

        SELECT
            p.profile_id AS ProfileId,
            p.name AS Name,
            p.min_temp_c AS MinTempC,
            p.max_temp_c AS MaxTempC,
            p.allowed_minutes_out AS AllowedMinutesOut,
            p.max_light_lux AS MaxLightLux,
            p.max_shock_g AS MaxShockG
        FROM product_profiles p
        JOIN shipments s ON s.profile_id = p.profile_id
        WHERE s.shipment_id = @ShipmentId;

        SELECT
            id AS Id,
            excursion_type AS ExcursionType,
            started_at AS StartedAt,
            ended_at AS EndedAt,
            peak_value AS PeakValue,
            degree_minutes AS DegreeMinutes,
            detected_at AS DetectedAt,
            detection AS Detection,
            data_completeness_pct AS DataCompletenessPct
        FROM excursions
        WHERE shipment_id = @ShipmentId
        ORDER BY started_at;
        """;

        await using var conn = await db.OpenConnectionAsync(ct);

        using var results = await conn.QueryMultipleAsync(
            new CommandDefinition(
                sql,
                new { ShipmentId = shipmentId },
                cancellationToken: ct));

        var row = await results.ReadSingleOrDefaultAsync<ShipmentRow>();

        if (row is null)
            return null;

        var profile = await results.ReadSingleAsync<ProductProfile>();
        var excursions = (await results.ReadAsync<Excursion>()).AsList();

        var summary = MapSummary(row);

        return new ShipmentDetail(
            summary.ShipmentId,
            summary.BatchId,
            summary.BeerName,
            summary.Brewer,
            summary.ContainerType,
            summary.CarrierId,
            summary.CarrierName,
            summary.TruckId,
            summary.Refrigerated,
            summary.Origin,
            summary.Destination,
            summary.DepartedAt,
            summary.ArrivedAt,
            summary.Status,
            summary.Verdict,
            summary.FlagTypes,
            summary.VerdictUpdatedAt,
            summary.ReviewOutcome,
            excursions.Count,
            profile,
            excursions,
            [],
            []);
    }

    /// <summary>
    /// Stores the processor's verdict and flag types. verdict_updated_at moves
    /// only when one of them changes. Seeded shipments keep their hand-written
    /// verdicts. Returns true when the row changed.
    /// </summary>
    public async Task<bool> UpdateVerdictAsync(
        string shipmentId,
        string verdict,
        string[] flagTypes,
        CancellationToken ct)
    {
        if (SeededShipments.Contains(shipmentId))
            return false;

        const string sql = """
            UPDATE shipments s
            SET verdict = @Verdict,
                flag_types = @FlagTypes,
                verdict_updated_at = now()
            WHERE s.shipment_id = @ShipmentId
              AND (s.verdict <> @Verdict
                   OR s.flag_types <> @FlagTypes::text[])
              AND NOT EXISTS (
                  SELECT 1 FROM readings r
                  WHERE r.shipment_id = s.shipment_id
                    AND r.boot_id LIKE 'seed%')
              AND NOT EXISTS (
                  SELECT 1 FROM excursions e
                  WHERE e.shipment_id = s.shipment_id
                    AND e.source = 'seed');
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        int rows = await conn.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                ShipmentId = shipmentId,
                Verdict = verdict,
                FlagTypes = flagTypes
            },
            cancellationToken: ct));

        return rows > 0;
    }

}
