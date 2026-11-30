namespace Cargo.Data.Models;

/// <summary>
/// A quality review of a shipment (ShipmentDetail.reviews). Matches `Review` in
/// web/src/api/types.ts. reviews is append-only: a later review adds a row, and the
/// latest outcome is copied to shipments.review_outcome.
/// </summary>
public sealed record Review(
    long Id,
    string Outcome,
    string Reviewer,
    string? Notes,
    DateTime CreatedAt);

/// <summary>Body of POST /api/shipments/{id}/reviews.</summary>
public sealed record NewReview(string? Outcome, string? Reviewer, string? Notes);

public enum ReviewResult
{
    Done,
    NotFound,
    NotArrived,
}
