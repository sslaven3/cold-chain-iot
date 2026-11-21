using Cargo.Data.Telemetry;
using Dapper;
using Npgsql;

namespace Cargo.Data.Repositories;

/// <summary>
/// Online/offline intervals per truck, built from the retained status topic. Each status
/// change closes the truck's open session and opens a new one.
/// </summary>
public sealed class ConnectivitySessionRepository(NpgsqlDataSource db)
{
    /// <summary>
    /// Applies one status message. Returns 1 when it opened a new session, 0 when it only
    /// repeated the truck's current state (the broker re-sends retained status to every new
    /// subscription, and QoS 1 can redeliver).
    /// </summary>
    /// <param name="receivedAt">
    /// When ingest received the message. The Last Will is fixed at connect time, so `at` is
    /// null or stale on offline transitions (contracts/status.schema.json); receivedAt is
    /// used unless an online message carries its own time.
    /// </param>
    public async Task<int> ApplyStatusAsync(StatusMessage status, DateTimeOffset receivedAt, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // Serialize connectivity session transitions per truck,
        // including when no existing session row is available to lock.
        await conn.ExecuteAsync(new CommandDefinition("""
            SELECT pg_advisory_xact_lock(
            hashtextextended(@TruckId, 0)
            );
            """,
            new { status.TruckId },
            transaction: tx,
            cancellationToken: ct));

        OpenSession? open = await conn.QuerySingleOrDefaultAsync<OpenSession>(new CommandDefinition("""
            SELECT id AS Id, state AS State, boot_id AS BootId, started_at AS StartedAt
            FROM connectivity_sessions
            WHERE truck_id = @TruckId AND ended_at IS NULL
            ORDER BY started_at DESC, id DESC
            LIMIT 1
            FOR UPDATE
            """, new { status.TruckId }, tx, cancellationToken: ct));

        bool sameBoot = status.BootId is null || open?.BootId == status.BootId;
        if (open is not null && open.State == status.State && sameBoot)
        {
            await tx.CommitAsync(ct);
            return 0;
        }

        DateTimeOffset at =
    (status.State == "online" && status.At is not null
        ? status.At.Value
        : receivedAt)
    .ToUniversalTime();

        if (open is not null && at.UtcDateTime < open.StartedAt)
        {
            await tx.CommitAsync(ct);
            return 0;
        }

        if (open is not null)
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE connectivity_sessions SET ended_at = GREATEST(started_at, @At) WHERE id = @Id
                """, new { open.Id, At = at }, tx, cancellationToken: ct));
        }

        // The payload can't tell a Last Will from a clean shutdown's offline. Both mean the
        // truck stopped reporting, and the Last Will is the case that matters, hence 'lwt'.
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO connectivity_sessions (truck_id, boot_id, state, started_at, ended_at, source)
            VALUES (@TruckId, @BootId, @State, @At, NULL, @Source)
            """, new
            {
                status.TruckId,
                BootId = status.BootId ?? open?.BootId,
                status.State,
                At = at,
            // The status contract does not distinguish a graceful
            // disconnect from a broker-generated Last Will.
            Source = "status"
        }, tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return 1;
    }

    private sealed record OpenSession(
    long Id,
    string State,
    string? BootId,
    DateTime StartedAt);
}
