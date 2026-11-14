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
                s.review_outcome AS ReviewOutcome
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
            row.ReviewOutcome);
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
    }
}
