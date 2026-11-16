using Cargo.Data.Models;
using Dapper;
using global::Cargo.Data.Models;
using Npgsql;

namespace Cargo.Data.Repositories;

/// <summary>
/// TODO (Nov 18, Leo): store detected excursions and list them by shipment. Late readings
/// can extend an excursion, so decide how a re-run avoids storing it twice.
/// detection and data_completeness_pct are NOT NULL (V001__schema_v1.sql).
/// </summary>

public sealed class ExcursionRepository(NpgsqlDataSource db)
{
    public async Task<IReadOnlyList<Excursion>> ListByShipmentAsync(
        string shipmentId,
        CancellationToken ct)
    {
        const string sql = """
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
              AND is_current = TRUE
            ORDER BY started_at, id;
            """;

        await using var conn =
            await db.OpenConnectionAsync(ct);

        var rows = await conn.QueryAsync<Excursion>(
            new CommandDefinition(
                sql,
                new { ShipmentId = shipmentId },
                cancellationToken: ct));

        return rows.AsList();
    }
}

