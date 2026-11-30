namespace Cargo.Data.Models;

/// <summary>
/// A run of missing sequence numbers in one truck boot (ShipmentDetail.coverageGaps).
/// Matches `CoverageGap` in web/src/api/types.ts. gapStartTime and gapEndTime are the
/// event times of the messages on either side of the hole. state is open (still
/// missing), backfilled (arrived late), or lost (never arrived).
/// </summary>
public sealed record CoverageGap(
    long Id,
    string BootId,
    long SeqFrom,
    long SeqTo,
    DateTime GapStartTime,
    DateTime? GapEndTime,
    string State,
    DateTime DetectedAt,
    DateTime? ResolvedAt);
