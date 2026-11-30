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


    public Task ReconcileAsync(
        string shipmentId,
        string truckId,
        IReadOnlyList<DetectedExcursion> detected,
        double completenessPct,
        CancellationToken ct)
    {
        return ReconcileAsync(
            shipmentId, truckId, detected, _ => completenessPct, ct);
    }

    /// <summary>
    /// Stores the detector's current view of a shipment's excursions. A stored
    /// excursion is the same one as a detected excursion when they have the
    /// same type and their time ranges overlap, so backfilled readings that
    /// move the start earlier update the row (same id, detected_at and
    /// detection) instead of replacing it.
    /// </summary>
    public async Task ReconcileAsync(
        string shipmentId,
        string truckId,
        IReadOnlyList<DetectedExcursion> detected,
        Func<DetectedExcursion, double> completenessPct,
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
            started_at AS StartedAt,
            ended_at AS EndedAt,
            last_observed_at AS LastObservedAt
        FROM excursions
        WHERE shipment_id = @ShipmentId
          AND source = 'processor'
        ORDER BY started_at;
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

            var match = existing
                .Where(e =>
                    !matchedIds.Contains(e.Id) &&
                    e.ExcursionType == excursion.ExcursionType &&
                    Overlaps(e, excursion))
                .OrderBy(e => Math.Abs(
                    (e.StartedAt - excursion.StartedAt.UtcDateTime).Ticks))
                .FirstOrDefault();

            if (match is not null)
            {
                const string updateSql = """
                UPDATE excursions
                SET started_at = @StartedAt,
                    ended_at = @EndedAt,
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
                        StartedAt = excursion.StartedAt.UtcDateTime,
                        EndedAt = excursion.EndedAt?.UtcDateTime,
                        LastObservedAt =
                            excursion.LastObservedAt.UtcDateTime,
                        excursion.PeakValue,
                        Completeness = completenessPct(excursion)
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
                )
                RETURNING id;
                """;

                var newId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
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
                        Completeness = completenessPct(excursion)
                    },
                    transaction: tx,
                    cancellationToken: ct));

                // A new excursion raises its alert (V007): critical for heat and
                // freeze, retroactive when it was found only in buffered readings.
                // Updates to an existing excursion don't raise another.
                await conn.ExecuteAsync(new CommandDefinition(
                    "SELECT raise_excursion_alert(@Id);",
                    new { Id = newId },
                    transaction: tx,
                    cancellationToken: ct));
            }
        }

        // Remove obsolete processor-generated excursions (for example, one that
        // backfilled readings merged into another). Every processor excursion has
        // an alert (V007); the alert stays as history, detached from the deleted
        // excursion, so the shipment's excursions always match what the detector
        // (and so the verdict) sees.
        foreach (var obsolete in existing.Where(
            e => !matchedIds.Contains(e.Id)))
        {
            const string deleteSql = """
            UPDATE alerts
            SET excursion_id = NULL
            WHERE excursion_id = @Id;

            DELETE FROM excursions
            WHERE id = @Id
              AND source = 'processor';
            """;

            await conn.ExecuteAsync(new CommandDefinition(
                deleteSql,
                new { obsolete.Id },
                transaction: tx,
                cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Both ranges run from the first to the last out-of-range reading seen.
    /// A re-run sees at least the readings the stored row was built from, so
    /// the same excursion always overlaps its stored row.
    /// </summary>
    private static bool Overlaps(
        ExistingExcursion stored,
        DetectedExcursion detected)
    {
        var storedEnd = stored.EndedAt
            ?? stored.LastObservedAt
            ?? stored.StartedAt;

        var detectedEnd = (detected.EndedAt
            ?? detected.LastObservedAt).UtcDateTime;

        return detected.StartedAt.UtcDateTime <= storedEnd
            && stored.StartedAt <= detectedEnd;
    }

    private sealed class ExistingExcursion
    {
        public long Id { get; set; }

        public string ExcursionType { get; set; } = "";

        public DateTime StartedAt { get; set; }

        public DateTime? EndedAt { get; set; }

        public DateTime? LastObservedAt { get; set; }
    }

}

