using Cargo.Data.Models;
using Dapper;
using Npgsql;

namespace Cargo.Data.Repositories;

/// <summary>
/// Coverage gaps: runs of sequence numbers missing from a truck boot. Readings and device
/// events share one seq counter per boot, so a seq is missing only when it's in neither
/// table. Seed boots (SeedData.SeedBoots) have hand-written gaps and are skipped.
///
/// The processor calls, every cycle:
///   1. DetectAsync: for each boot that received data recently, find holes and record
///      new ones. A hole is recorded only once the message after it has been stored for
///      Grace, so brief reordering between the two ingest workers never counts. A new
///      hole is open, with a warning alert. A hole whose next message arrived more than
///      Recent ago is skipped, not recorded: before Nov 22, 2026 device events weren't
///      stored, so old single-seq holes are mostly door events, not lost readings, and
///      the processor's first start (which scans from the epoch) must not report them.
///   2. ResolveAsync: an open gap whose messages have all arrived becomes backfilled.
///      One still missing messages LostAfter after it was found becomes lost, with a
///      second alert.
///   3. RaiseOfflineAlertsAsync: an info alert for each recent offline connectivity
///      session (written by ingest from status messages and the Last Will).
/// Alerts name the shipment the truck was carrying when the gap started, if any.
/// </summary>
public sealed class CoverageGapRepository(NpgsqlDataSource db)
{
    /// <summary>How long a hole must last before it's recorded.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    /// <summary>How far back each cycle re-scans, so a hole is still seen once Grace passes.</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromMinutes(3);

    /// <summary>An open gap still missing messages this long after it was found is lost.</summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromMinutes(10);

    /// <summary>Holes and offline sessions older than this are history: skipped.</summary>
    public static readonly TimeSpan Recent = TimeSpan.FromHours(1);

    /// <summary>Records new holes in boots that received data since `since` (minus Lookback).</summary>
    public async Task<int> DetectAsync(DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        var from = since - Lookback;
        await using var conn = await db.OpenConnectionAsync(ct);

        var boots = await conn.QueryAsync<(string TruckId, string BootId)>(new CommandDefinition(
            """
            SELECT truck_id, boot_id FROM readings
            WHERE received_at >= @From AND boot_id NOT LIKE @SeedBoots
            UNION
            SELECT truck_id, boot_id FROM device_events
            WHERE received_at >= @From AND boot_id NOT LIKE @SeedBoots;
            """,
            new { From = from, SeedData.SeedBoots },
            cancellationToken: ct));

        int recorded = 0;
        foreach (var (truckId, bootId) in boots)
            recorded += await DetectBootAsync(conn, truckId, bootId, from, now, ct);

        return recorded;
    }

    private static async Task<int> DetectBootAsync(
        NpgsqlConnection conn, string truckId, string bootId,
        DateTimeOffset from, DateTimeOffset now, CancellationToken ct)
    {
        // Scan from the last message before the earliest recent one, so a hole just
        // before the recent messages is seen with both of its neighbors.
        var holes = (await conn.QueryAsync<Hole>(new CommandDefinition(
            """
            -- Each part reads only what it needs: the earliest recent seq (by received_at),
            -- the last seq before it (by the (truck, boot, seq) indexes), then the
            -- messages from there on. Readings and events share the seq counter.
            WITH recent AS (
                SELECT least(
                    (SELECT min(seq) FROM readings
                     WHERE truck_id = @TruckId AND boot_id = @BootId AND received_at >= @From),
                    (SELECT min(seq) FROM device_events
                     WHERE truck_id = @TruckId AND boot_id = @BootId AND received_at >= @From)
                ) AS seq
            ),
            floor AS (
                SELECT coalesce(
                    greatest(
                        (SELECT max(r.seq) FROM readings r
                         WHERE r.truck_id = @TruckId AND r.boot_id = @BootId
                           AND r.seq < (SELECT seq FROM recent)),
                        (SELECT max(e.seq) FROM device_events e
                         WHERE e.truck_id = @TruckId AND e.boot_id = @BootId
                           AND e.seq < (SELECT seq FROM recent))),
                    (SELECT seq FROM recent)) AS seq
            ),
            msgs AS (
                SELECT seq, event_time, received_at FROM readings
                WHERE truck_id = @TruckId AND boot_id = @BootId
                  AND seq >= (SELECT seq FROM floor)
                UNION ALL
                SELECT seq, event_time, received_at FROM device_events
                WHERE truck_id = @TruckId AND boot_id = @BootId
                  AND seq >= (SELECT seq FROM floor)
            ),
            ordered AS (
                SELECT seq, event_time,
                       lead(seq) OVER w AS next_seq,
                       lead(event_time) OVER w AS next_time,
                       lead(received_at) OVER w AS next_received
                FROM msgs
                WINDOW w AS (ORDER BY seq)
            )
            SELECT seq + 1 AS SeqFrom, next_seq - 1 AS SeqTo,
                   event_time AS GapStart, next_time AS GapEnd,
                   next_received AS NextReceived
            FROM ordered
            WHERE next_seq > seq + 1
            ORDER BY seq;
            """,
            new { TruckId = truckId, BootId = bootId, From = from },
            cancellationToken: ct))).ToList();

        int recorded = 0;
        foreach (var hole in holes.Where(h =>
                     h.NextReceived <= now - Grace && h.NextReceived >= now - Recent))
        {
            await using var tx = await conn.BeginTransactionAsync(ct);

            // A hole inside a known gap (any state) is that gap, or what's left of it.
            var gapId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                """
                INSERT INTO coverage_gaps (truck_id, boot_id, seq_from, seq_to, gap_start_time,
                                           gap_end_time, state, detected_at, resolved_at)
                SELECT @TruckId, @BootId, @SeqFrom, @SeqTo, @GapStart, @GapEnd,
                       'open', @Now, NULL
                WHERE NOT EXISTS (
                    SELECT 1 FROM coverage_gaps g
                    WHERE g.truck_id = @TruckId AND g.boot_id = @BootId
                      AND g.seq_from <= @SeqTo AND g.seq_to >= @SeqFrom)
                ON CONFLICT (truck_id, boot_id, seq_from) DO NOTHING
                RETURNING id;
                """,
                new
                {
                    TruckId = truckId, BootId = bootId,
                    hole.SeqFrom, hole.SeqTo, hole.GapStart, hole.GapEnd,
                    Now = now,
                },
                transaction: tx,
                cancellationToken: ct));

            if (gapId is not null)
            {
                recorded++;
                await RaiseGapAlertAsync(conn, tx, gapId.Value,
                    "'%s: readings seq %s-%s missing (%s readings)'", "warning", now, ct);
            }

            await tx.CommitAsync(ct);
        }

        return recorded;
    }

    /// <summary>Moves open gaps to backfilled (all arrived) or lost (LostAfter passed).</summary>
    public async Task<(int Backfilled, int Lost)> ResolveAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);

        var open = await conn.QueryAsync<OpenGap>(new CommandDefinition(
            """
            SELECT g.id AS Id, g.detected_at AS DetectedAt,
                   g.seq_to - g.seq_from + 1 AS Size,
                   (SELECT count(*) FROM (
                        SELECT seq FROM readings r
                        WHERE r.truck_id = g.truck_id AND r.boot_id = g.boot_id
                          AND r.seq BETWEEN g.seq_from AND g.seq_to
                        UNION
                        SELECT seq FROM device_events e
                        WHERE e.truck_id = g.truck_id AND e.boot_id = g.boot_id
                          AND e.seq BETWEEN g.seq_from AND g.seq_to) present) AS Present
            FROM coverage_gaps g
            WHERE g.state = 'open' AND g.boot_id NOT LIKE @SeedBoots;
            """,
            new { SeedData.SeedBoots },
            cancellationToken: ct));

        int backfilled = 0, lost = 0;
        foreach (var gap in open)
        {
            string? state = gap.Present >= gap.Size ? "backfilled"
                : gap.DetectedAt <= now - LostAfter ? "lost"
                : null;
            if (state is null)
                continue;

            await using var tx = await conn.BeginTransactionAsync(ct);

            int changed = await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE coverage_gaps SET state = @State, resolved_at = @Now
                WHERE id = @Id AND state = 'open';
                """,
                new { gap.Id, State = state, Now = now },
                transaction: tx,
                cancellationToken: ct));

            if (changed > 0 && state == "lost")
            {
                // "%s never arrived" counts what's still missing.
                await RaiseGapAlertAsync(conn, tx, gap.Id,
                    $"'%s: readings seq %s-%s lost ({gap.Size - gap.Present} never arrived)'",
                    "warning", now, ct);
            }

            await tx.CommitAsync(ct);

            if (changed > 0 && state == "lost") lost++;
            else if (changed > 0) backfilled++;
        }

        return (backfilled, lost);
    }

    /// <summary>An info alert for each offline session that started recently, once.</summary>
    public async Task<int> RaiseOfflineAlertsAsync(
        DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        var from = since - Lookback > now - Recent ? since - Lookback : now - Recent;
        await using var conn = await db.OpenConnectionAsync(ct);

        return await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO alerts (shipment_id, truck_id, alert_type, severity, retroactive,
                                message, raised_at)
            SELECT (SELECT s.shipment_id FROM shipments s
                    WHERE s.truck_id = c.truck_id
                      AND s.departed_at <= c.started_at
                      AND (s.arrived_at IS NULL OR s.arrived_at > c.started_at)
                    ORDER BY s.departed_at DESC LIMIT 1),
                   c.truck_id, 'offline', 'info', false,
                   c.truck_id || ' offline' ||
                       CASE c.source WHEN 'lwt' THEN ' (Last Will)' ELSE '' END,
                   c.started_at
            FROM connectivity_sessions c
            WHERE c.state = 'offline'
              AND c.started_at >= @From
              AND coalesce(c.boot_id, '') NOT LIKE @SeedBoots
              AND NOT EXISTS (
                  SELECT 1 FROM alerts a
                  WHERE a.alert_type = 'offline'
                    AND a.truck_id = c.truck_id
                    AND a.raised_at = c.started_at);
            """,
            new { From = from, SeedData.SeedBoots },
            cancellationToken: ct));
    }

    /// <summary>The gaps on a shipment's truck that start inside its window, oldest first.</summary>
    public static string ForShipmentSql => """
        SELECT g.id AS Id, g.boot_id AS BootId, g.seq_from AS SeqFrom, g.seq_to AS SeqTo,
               g.gap_start_time AS GapStartTime, g.gap_end_time AS GapEndTime,
               g.state AS State, g.detected_at AS DetectedAt, g.resolved_at AS ResolvedAt
        FROM coverage_gaps g
        JOIN shipments s ON s.shipment_id = @ShipmentId
        WHERE g.truck_id = s.truck_id
          AND s.departed_at IS NOT NULL
          AND g.gap_start_time >= s.departed_at
          AND (s.arrived_at IS NULL OR g.gap_start_time < s.arrived_at)
        ORDER BY g.gap_start_time, g.id;
        """;

    /// <summary>
    /// A coverage_gap alert for gap `gapId`. `messageFormat` is a SQL format() string
    /// literal taking the truck, seq_from, seq_to, and (for open gaps) the gap's size.
    /// </summary>
    private static Task RaiseGapAlertAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, long gapId,
        string messageFormat, string severity, DateTimeOffset now, CancellationToken ct)
    {
        var sql = $"""
            INSERT INTO alerts (shipment_id, truck_id, alert_type, severity, retroactive,
                                message, raised_at)
            SELECT (SELECT s.shipment_id FROM shipments s
                    WHERE s.truck_id = g.truck_id
                      AND s.departed_at <= g.gap_start_time
                      AND (s.arrived_at IS NULL OR s.arrived_at > g.gap_start_time)
                    ORDER BY s.departed_at DESC LIMIT 1),
                   g.truck_id, 'coverage_gap', @Severity, false,
                   format({messageFormat}, g.truck_id, g.seq_from, g.seq_to,
                          g.seq_to - g.seq_from + 1),
                   @Now
            FROM coverage_gaps g
            WHERE g.id = @GapId;
            """;

        return conn.ExecuteAsync(new CommandDefinition(
            sql, new { GapId = gapId, Severity = severity, Now = now },
            transaction: tx, cancellationToken: ct));
    }

    private sealed class Hole
    {
        public long SeqFrom { get; set; }
        public long SeqTo { get; set; }
        public DateTime GapStart { get; set; }
        public DateTime GapEnd { get; set; }
        public DateTime NextReceived { get; set; }
    }

    private sealed class OpenGap
    {
        public long Id { get; set; }
        public DateTime DetectedAt { get; set; }
        public long Size { get; set; }
        public long Present { get; set; }
    }
}
