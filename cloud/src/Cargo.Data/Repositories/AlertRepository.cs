using Cargo.Data.Models;
using Dapper;
using Npgsql;

namespace Cargo.Data.Repositories;

/// <summary>
/// Alerts raised by the processor (excursions, verdict changes; V007) and the dev seed.
/// Acknowledging one also writes an audit_log entry, as the seed does.
/// </summary>
public sealed class AlertRepository(NpgsqlDataSource db)
{
    private const string Columns = """
        id AS Id,
        shipment_id AS ShipmentId,
        truck_id AS TruckId,
        excursion_id AS ExcursionId,
        alert_type AS AlertType,
        severity AS Severity,
        retroactive AS Retroactive,
        message AS Message,
        raised_at AS RaisedAt,
        acknowledged_at AS AcknowledgedAt,
        acknowledged_by AS AcknowledgedBy
        """;

    /// <summary>Newest first, optionally for one shipment or only unacknowledged ones.</summary>
    public async Task<IReadOnlyList<Alert>> ListAsync(
        string? shipmentId,
        bool unacknowledgedOnly,
        int limit,
        CancellationToken ct)
    {
        var sql = $"""
            SELECT {Columns}
            FROM alerts
            WHERE (@ShipmentId::text IS NULL OR shipment_id = @ShipmentId)
              AND (NOT @Unacknowledged OR acknowledged_at IS NULL)
            ORDER BY raised_at DESC, id DESC
            LIMIT @Limit;
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        var rows = await conn.QueryAsync<Alert>(new CommandDefinition(
            sql,
            new { ShipmentId = shipmentId, Unacknowledged = unacknowledgedOnly, Limit = limit },
            cancellationToken: ct));

        return rows.AsList();
    }

    public async Task<Alert?> GetByIdAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);

        return await conn.QuerySingleOrDefaultAsync<Alert>(new CommandDefinition(
            $"SELECT {Columns} FROM alerts WHERE id = @Id;",
            new { Id = id },
            cancellationToken: ct));
    }

    /// <summary>
    /// Marks an alert acknowledged by `by` and records it in audit_log, in one statement,
    /// so an acknowledgement is never stored without its audit entry.
    /// </summary>
    public async Task<AcknowledgeResult> AcknowledgeAsync(
        long id,
        string by,
        CancellationToken ct)
    {
        const string sql = """
            WITH acked AS (
                UPDATE alerts
                SET acknowledged_at = now(), acknowledged_by = @By
                WHERE id = @Id AND acknowledged_at IS NULL
                RETURNING id, shipment_id, acknowledged_at, acknowledged_by
            )
            INSERT INTO audit_log (at, actor, entity, entity_id, action, details)
            SELECT acknowledged_at, acknowledged_by, 'alert', id::text, 'acknowledged',
                   jsonb_build_object('shipment_id', shipment_id)
            FROM acked;
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        int rows = await conn.ExecuteAsync(new CommandDefinition(
            sql, new { Id = id, By = by }, cancellationToken: ct));

        if (rows > 0)
            return AcknowledgeResult.Done;

        bool exists = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM alerts WHERE id = @Id);",
            new { Id = id },
            cancellationToken: ct));

        return exists ? AcknowledgeResult.AlreadyAcknowledged : AcknowledgeResult.NotFound;
    }
}
