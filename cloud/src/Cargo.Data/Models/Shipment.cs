using System.Numerics;

namespace Cargo.Data.Models;

/// <summary>
/// TODO (Nov 18, Leo): add the fields from `ShipmentSummary` in web/src/api/types.ts.
/// status is derived from departedAt and arrivedAt. carrierName and refrigerated are
/// joined in (contracts/api-draft.md, "Derived fields").
/// </summary>
public sealed record Place(
    string Name,
    string? Zip,
    double? Lat,
    double? Lon);

public sealed record ShipmentSummary(
    string ShipmentId,
    string BatchId,
    string BeerName,
    string Brewer,
    string ContainerType,
    string CarrierId,
    string CarrierName,
    string TruckId,
    bool Refrigerated,
    Place Origin,
    Place Destination,
    DateTime? DepartedAt,
    DateTime? ArrivedAt,
    string Status,
    string Verdict,
    string[] FlagTypes,
    DateTime? VerdictUpdatedAt,
    string? ReviewOutcome,
    int ExcursionCount);

public sealed record ProductProfile(
    string ProfileId,
    string Name,
    float MinTempC,
    float MaxTempC,
    int AllowedMinutesOut,
    float? MaxLightLux,
    float? MaxShockG);

public sealed record ShipmentDetail(
    string ShipmentId,
    string BatchId,
    string BeerName,
    string Brewer,
    string ContainerType,
    string CarrierId,
    string CarrierName,
    string TruckId,
    bool Refrigerated,
    Place Origin,
    Place Destination,
    DateTime? DepartedAt,
    DateTime? ArrivedAt,
    string Status,
    string Verdict,
    string[] FlagTypes,
    DateTime? VerdictUpdatedAt,
    string? ReviewOutcome,
    int ExcursionCount,
    ProductProfile Profile,
    IReadOnlyList<Excursion> Excursions,
    IReadOnlyList<CoverageGap> CoverageGaps,
    IReadOnlyList<object> Reviews);
