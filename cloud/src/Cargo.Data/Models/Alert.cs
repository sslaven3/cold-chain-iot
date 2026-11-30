namespace Cargo.Data.Models;

/// <summary>
/// GET /api/alerts. Matches `Alert` in web/src/api/types.ts. alertType is excursion,
/// coverage_gap, offline, or verdict_changed; severity is info, warning, or critical.
/// retroactive means it was found only after a truck replayed buffered readings.
/// </summary>
public sealed record Alert(
    long Id,
    string? ShipmentId,
    string TruckId,
    long? ExcursionId,
    string AlertType,
    string Severity,
    bool Retroactive,
    string Message,
    DateTime RaisedAt,
    DateTime? AcknowledgedAt,
    string? AcknowledgedBy);

/// <summary>Body of POST /api/alerts/{id}/acknowledge: who acknowledged it.</summary>
public sealed record AcknowledgeRequest(string? By);

public enum AcknowledgeResult
{
    Done,
    NotFound,
    AlreadyAcknowledged,
}
