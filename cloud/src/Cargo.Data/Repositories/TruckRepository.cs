using Cargo.Data.Models;
using Dapper;
using Npgsql;

namespace Cargo.Data.Repositories;

public sealed class TruckRepository(NpgsqlDataSource db)
{
    public async Task<IReadOnlyList<Truck>> ListAsync(CancellationToken ct)
    {
        const string sql = """
            SELECT truck_id, carrier_id, label, refrigerated, created_at
            FROM trucks
            ORDER BY truck_id
            """;
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<Truck>(new CommandDefinition(sql, cancellationToken: ct));
        return rows.AsList();
    }
}
