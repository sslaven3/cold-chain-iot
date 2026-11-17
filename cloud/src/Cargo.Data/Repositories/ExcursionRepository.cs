using Cargo.Data.Models;
using Dapper;
using global::Cargo.Data.Models;
using Npgsql;
using Cargo.Data.Excursions;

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


    public async Task ReconcileAsync(
        string shipmentId,
        string truckId,
        IReadOnlyList<DetectedExcursion> detected,
        double completenessPct,
        CancellationToken ct)
    {
        if (SeededShipments.Contains(shipmentId))
            return;

        await using var conn =
            await db.OpenConnectionAsync(ct);

        await using var tx =
            await conn.BeginTransactionAsync(ct);

        // Serialize evaluations for the same shipment.
        await conn.ExecuteAsync(new CommandDefinition(
            """
        SELECT shipment_id
        FROM shipments
        WHERE shipment_id = @ShipmentId
        FOR UPDATE;
        """,
            new { ShipmentId = shipmentId },
            transaction: tx,
            cancellationToken: ct));

        // Protect seeded shipments from modification.
        var isSeeded = await conn.ExecuteScalarAsync<bool>(
            new CommandDefinition(
                """
            SELECT EXISTS (
                SELECT 1
                FROM readings
                WHERE shipment_id = @ShipmentId
                  AND boot_id LIKE 'seed%'
            ) OR EXISTS (
                SELECT 1
                FROM excursions
                WHERE shipment_id = @ShipmentId
                  AND source = 'seed'
            );
            """,
                new { ShipmentId = shipmentId },
                transaction: tx,
                cancellationToken: ct));

        if (isSeeded)
        {
            await tx.CommitAsync(ct);
            return;
        }

        const string selectSql = """
        SELECT
            id AS Id,
            excursion_type AS ExcursionType,
            started_at AS StartedAt
        FROM excursions
        WHERE shipment_id = @ShipmentId
          AND source = 'processor';
        """;

        var existing = (await conn.QueryAsync<ExistingExcursion>(
            new CommandDefinition(
                selectSql,
                new { ShipmentId = shipmentId },
                transaction: tx,
                cancellationToken: ct))).ToList();

        var matchedIds = new HashSet<long>();

        foreach (var excursion in detected)
        {
            if (SeededShipments.Contains(shipmentId))
                continue;

            ct.ThrowIfCancellationRequested();

            var match = existing.FirstOrDefault(e =>
                !matchedIds.Contains(e.Id) &&
                e.ExcursionType == excursion.ExcursionType &&
                e.StartedAt == excursion.StartedAt.UtcDateTime);

            if (match is not null)
            {
                const string updateSql = """
                UPDATE excursions
                SET ended_at = @EndedAt,
                    last_observed_at = @LastObservedAt,
                    peak_value = @PeakValue,
                    data_completeness_pct = @Completeness
                WHERE id = @Id
                  AND source = 'processor';
                """;

                await conn.ExecuteAsync(new CommandDefinition(
                    updateSql,
                    new
                    {
                        match.Id,
                        EndedAt = excursion.EndedAt?.UtcDateTime,
                        LastObservedAt =
                            excursion.LastObservedAt.UtcDateTime,
                        excursion.PeakValue,
                        Completeness = completenessPct
                    },
                    transaction: tx,
                    cancellationToken: ct));

                matchedIds.Add(match.Id);
            }
            else
            {
                const string insertSql = """
                INSERT INTO excursions (
                    shipment_id,
                    truck_id,
                    excursion_type,
                    started_at,
                    ended_at,
                    last_observed_at,
                    peak_value,
                    degree_minutes,
                    detected_at,
                    detection,
                    data_completeness_pct,
                    source
                )
                VALUES (
                    @ShipmentId,
                    @TruckId,
                    @ExcursionType,
                    @StartedAt,
                    @EndedAt,
                    @LastObservedAt,
                    @PeakValue,
                    NULL,
                    now(),
                    @Detection,
                    @Completeness,
                    'processor'
                );
                """;

                await conn.ExecuteAsync(new CommandDefinition(
                    insertSql,
                    new
                    {
                        ShipmentId = shipmentId,
                        TruckId = truckId,
                        excursion.ExcursionType,
                        StartedAt =
                            excursion.StartedAt.UtcDateTime,
                        EndedAt =
                            excursion.EndedAt?.UtcDateTime,
                        LastObservedAt =
                            excursion.LastObservedAt.UtcDateTime,
                        excursion.PeakValue,
                        Detection = excursion.StartedBuffered
                            ? "retroactive"
                            : "live",
                        Completeness = completenessPct
                    },
                    transaction: tx,
                    cancellationToken: ct));
            }
        }

        // Remove obsolete processor-generated excursions,
        // but preserve anything referenced by an alert.
        foreach (var obsolete in existing.Where(
            e => !matchedIds.Contains(e.Id)))
        {
            const string deleteSql = """
            DELETE FROM excursions e
            WHERE e.id = @Id
              AND e.source = 'processor'
              AND NOT EXISTS (
                  SELECT 1
                  FROM alerts a
                  WHERE a.excursion_id = e.id
              );
            """;

            await conn.ExecuteAsync(new CommandDefinition(
                deleteSql,
                new { obsolete.Id },
                transaction: tx,
                cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
    }

    private sealed class ExistingExcursion
    {
        public long Id { get; set; }

        public string ExcursionType { get; set; } = "";

        public DateTime StartedAt { get; set; }
    }

}

