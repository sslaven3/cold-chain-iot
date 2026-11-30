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
        var sql = """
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

        """ + CoverageGapRepository.ForShipmentSql + """

        SELECT id AS Id, outcome AS Outcome, reviewer AS Reviewer, notes AS Notes,
               created_at AS CreatedAt
        FROM reviews
        WHERE shipment_id = @ShipmentId
        ORDER BY created_at, id;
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
        var gaps = (await results.ReadAsync<CoverageGap>()).AsList();
        var reviews = (await results.ReadAsync<Review>()).AsList();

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
            gaps,
            reviews);
    }

    /// <summary>
    /// Stores the processor's verdict and flag types. verdict_updated_at moves
    /// only when one of them changes. Seeded shipments keep their hand-written
    /// verdicts. A change also raises a verdict_changed alert. Returns true when
    /// the row changed.
    /// </summary>
    public async Task<bool> UpdateVerdictAsync(
        string shipmentId,
        string verdict,
        string[] flagTypes,
        CancellationToken ct)
    {
        if (SeededShipments.Contains(shipmentId))
            return false;

        // The update and its verdict_changed alert are one statement. Every CTE
        // reads the same snapshot, so "previous" sees the verdict before the update.
        // Severity: warning when the new verdict is Flagged or Incomplete, else info.
        // The rows counted are the alerts inserted, one per changed shipment.
        const string sql = """
            WITH previous AS (
                SELECT verdict, flag_types
                FROM shipments
                WHERE shipment_id = @ShipmentId
            ),
            changed AS (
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
                        AND e.source = 'seed')
                RETURNING s.shipment_id, s.truck_id, s.verdict, s.flag_types,
                          s.verdict_updated_at
            )
            INSERT INTO alerts (shipment_id, truck_id, alert_type, severity,
                                retroactive, message, raised_at)
            SELECT c.shipment_id, c.truck_id, 'verdict_changed',
                   CASE WHEN c.verdict LIKE 'Flagged%' OR c.verdict LIKE 'Incomplete%'
                        THEN 'warning' ELSE 'info' END,
                   false,
                   format('%s verdict changed from %s%s to %s%s', c.shipment_id,
                          p.verdict,
                          CASE WHEN cardinality(p.flag_types) > 0
                               THEN ' (' || array_to_string(p.flag_types, ', ') || ')'
                               ELSE '' END,
                          c.verdict,
                          CASE WHEN cardinality(c.flag_types) > 0
                               THEN ' (' || array_to_string(c.flag_types, ', ') || ')'
                               ELSE '' END),
                   c.verdict_updated_at
            FROM changed c CROSS JOIN previous p;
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

    /// <summary>
    /// Inserts a shipment: scheduled, or with departed_at (and arrived_at) for a trip that
    /// already happened. The verdict starts as Pending (the column default). Reports a
    /// duplicate id, an unknown profile, carrier, or truck, or a trip that overlaps another
    /// on the same truck (TruckBusy) instead of throwing.
    /// </summary>
    public async Task<ShipmentChange> CreateAsync(
        NewShipment s,
        CancellationToken ct)
    {
        const string sql = """
            INSERT INTO shipments (
                shipment_id, batch_id, beer_name, brewer, container_type,
                packaging_material, profile_id, carrier_id, truck_id,
                origin_name, origin_zip, origin_lat, origin_lon,
                destination_name, destination_zip, destination_lat, destination_lon,
                departed_at, arrived_at, lifecycle_changed_at)
            VALUES (
                @ShipmentId, @BatchId, @BeerName, @Brewer, @ContainerType,
                @PackagingMaterial, @ProfileId, @CarrierId, @TruckId,
                @OriginName, @OriginZip, @OriginLat, @OriginLon,
                @DestinationName, @DestinationZip, @DestinationLat, @DestinationLon,
                @DepartedAt::timestamptz, @ArrivedAt::timestamptz,
                CASE WHEN @DepartedAt::timestamptz IS NOT NULL THEN now() END);
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        try
        {
            await conn.ExecuteAsync(new CommandDefinition(
                sql,
                new
                {
                    s.ShipmentId,
                    s.BatchId,
                    s.BeerName,
                    s.Brewer,
                    s.ContainerType,
                    s.PackagingMaterial,
                    s.ProfileId,
                    s.CarrierId,
                    s.TruckId,
                    OriginName = s.Origin?.Name,
                    OriginZip = s.Origin?.Zip,
                    OriginLat = s.Origin?.Lat,
                    OriginLon = s.Origin?.Lon,
                    DestinationName = s.Destination?.Name,
                    DestinationZip = s.Destination?.Zip,
                    DestinationLat = s.Destination?.Lat,
                    DestinationLon = s.Destination?.Lon,
                    DepartedAt = s.DepartedAt?.ToUniversalTime(),
                    ArrivedAt = s.ArrivedAt?.ToUniversalTime(),
                },
                cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return ShipmentChange.DuplicateId;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ExclusionViolation)
        {
            return ShipmentChange.TruckBusy;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return e.ConstraintName switch
            {
                "shipments_profile_id_fkey" => ShipmentChange.UnknownProfile,
                "shipments_carrier_id_fkey" => ShipmentChange.UnknownCarrier,
                "shipments_truck_id_fkey" => ShipmentChange.UnknownTruck,
                _ => throw new InvalidOperationException(
                    $"Unexpected foreign key violation on {e.ConstraintName}.", e),
            };
        }

        return ShipmentChange.Done;
    }

    /// <summary>
    /// Sets departed_at (default now). A truck can carry one shipment at a time, so a
    /// departure that overlaps another shipment on the same truck is TruckBusy
    /// (V003's exclusion constraint).
    /// </summary>
    public async Task<ShipmentChange> DepartAsync(
        string shipmentId,
        DateTime? at,
        CancellationToken ct)
    {
        const string sql = """
            UPDATE shipments
            SET departed_at = COALESCE(@At::timestamptz, now()),
                lifecycle_changed_at = now()
            WHERE shipment_id = @ShipmentId
              AND departed_at IS NULL;
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        int rows;
        try
        {
            rows = await conn.ExecuteAsync(new CommandDefinition(
                sql, new { ShipmentId = shipmentId, At = at }, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ExclusionViolation)
        {
            return ShipmentChange.TruckBusy;
        }

        if (rows > 0)
            return ShipmentChange.Done;

        var state = await ReadTimesAsync(conn, shipmentId, ct);
        return state is null ? ShipmentChange.NotFound : ShipmentChange.AlreadyDeparted;
    }

    /// <summary>
    /// Sets arrived_at (default now). The shipment must have departed, must not have
    /// arrived yet, and can't arrive before it departed.
    /// </summary>
    public async Task<ShipmentChange> ArriveAsync(
        string shipmentId,
        DateTime? at,
        CancellationToken ct)
    {
        const string sql = """
            UPDATE shipments
            SET arrived_at = COALESCE(@At::timestamptz, now()),
                lifecycle_changed_at = now()
            WHERE shipment_id = @ShipmentId
              AND departed_at IS NOT NULL
              AND arrived_at IS NULL
              AND COALESCE(@At::timestamptz, now()) >= departed_at;
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        int rows = await conn.ExecuteAsync(new CommandDefinition(
            sql, new { ShipmentId = shipmentId, At = at }, cancellationToken: ct));

        if (rows > 0)
            return ShipmentChange.Done;

        var state = await ReadTimesAsync(conn, shipmentId, ct);

        if (state is null)
            return ShipmentChange.NotFound;
        if (state.DepartedAt is null)
            return ShipmentChange.NotDeparted;
        if (state.ArrivedAt is not null)
            return ShipmentChange.AlreadyArrived;
        return ShipmentChange.ArrivalBeforeDeparture;
    }

    /// <summary>
    /// Records a review of an arrived shipment: appends to reviews, sets
    /// shipments.review_outcome to this (latest) outcome, and writes an audit_log entry,
    /// all in one statement. Earlier reviews stay as history.
    /// </summary>
    public async Task<ReviewResult> AddReviewAsync(
        string shipmentId,
        string outcome,
        string reviewer,
        string? notes,
        CancellationToken ct)
    {
        const string sql = """
            WITH target AS (
                SELECT shipment_id FROM shipments
                WHERE shipment_id = @ShipmentId AND arrived_at IS NOT NULL
            ),
            review AS (
                INSERT INTO reviews (shipment_id, outcome, reviewer, notes)
                SELECT shipment_id, @Outcome, @Reviewer, @Notes FROM target
                RETURNING shipment_id, outcome, reviewer, created_at
            ),
            updated AS (
                UPDATE shipments s SET review_outcome = r.outcome
                FROM review r WHERE s.shipment_id = r.shipment_id
                RETURNING s.shipment_id
            )
            INSERT INTO audit_log (at, actor, entity, entity_id, action, details)
            SELECT r.created_at, r.reviewer, 'review', r.shipment_id, 'recorded',
                   jsonb_build_object('outcome', r.outcome)
            FROM review r JOIN updated u USING (shipment_id);
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        int rows = await conn.ExecuteAsync(new CommandDefinition(
            sql,
            new { ShipmentId = shipmentId, Outcome = outcome, Reviewer = reviewer, Notes = notes },
            cancellationToken: ct));

        if (rows > 0)
            return ReviewResult.Done;

        var state = await ReadTimesAsync(conn, shipmentId, ct);
        return state is null ? ReviewResult.NotFound : ReviewResult.NotArrived;
    }

    /// <summary>
    /// Shipments whose departure or arrival changed in [since, until), so the processor
    /// re-evaluates them even when no new readings arrived. Seeded shipments are skipped.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListLifecycleChangedIdsAsync(
        DateTimeOffset since,
        DateTimeOffset until,
        CancellationToken ct)
    {
        const string sql = """
            SELECT shipment_id
            FROM shipments
            WHERE lifecycle_changed_at >= @Since
              AND lifecycle_changed_at < @Until
            ORDER BY shipment_id;
            """;

        await using var conn = await db.OpenConnectionAsync(ct);

        var ids = await conn.QueryAsync<string>(new CommandDefinition(
            sql, new { Since = since, Until = until }, cancellationToken: ct));

        return ids.Where(id => !SeededShipments.Contains(id)).ToList();
    }

    private static async Task<ShipmentTimes?> ReadTimesAsync(
        NpgsqlConnection conn,
        string shipmentId,
        CancellationToken ct)
    {
        return await conn.QuerySingleOrDefaultAsync<ShipmentTimes>(new CommandDefinition(
            """
            SELECT departed_at AS DepartedAt, arrived_at AS ArrivedAt
            FROM shipments
            WHERE shipment_id = @ShipmentId;
            """,
            new { ShipmentId = shipmentId },
            cancellationToken: ct));
    }

    private sealed class ShipmentTimes
    {
        public DateTime? DepartedAt { get; set; }
        public DateTime? ArrivedAt { get; set; }
    }
}
