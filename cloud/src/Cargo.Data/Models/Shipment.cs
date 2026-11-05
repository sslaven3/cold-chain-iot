namespace Cargo.Data.Models;

/// <summary>
/// TODO (Nov 18, Leo): add the fields from `ShipmentSummary` in web/src/api/types.ts.
/// status is derived from departedAt and arrivedAt. carrierName and refrigerated are
/// joined in (contracts/api-draft.md, "Derived fields").
/// </summary>
public sealed record ShipmentSummary;

/// <summary>
/// TODO (Nov 18, Leo): ShipmentSummary plus profile and excursions, per `ShipmentDetail`
/// in web/src/api/types.ts. coverageGaps and reviews stay empty for now.
/// </summary>
public sealed record ShipmentDetail;
