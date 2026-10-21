namespace Cargo.Data.Models;

// Npgsql reads timestamptz as DateTime (Kind = Utc); Dapper's positional-record mapping
// needs the exact type, so DB-mapped records use DateTime, not DateTimeOffset.
public sealed record Truck(
    string TruckId,
    string CarrierId,
    string? Label,
    bool Refrigerated,
    DateTime CreatedAt);
