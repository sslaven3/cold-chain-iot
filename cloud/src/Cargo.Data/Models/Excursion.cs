namespace Cargo.Data.Models;

/// <summary>
/// TODO (Nov 18, Leo): add the columns of the excursions table (V001__schema_v1.sql),
/// matching `Excursion` in web/src/api/types.ts. ExcursionTypes is in Verdicts.cs.
/// </summary>
public sealed record Excursion(
    long Id,
    string ExcursionType,
    DateTime StartedAt,
    DateTime? EndedAt,
    float PeakValue,
    float? DegreeMinutes,
    DateTime DetectedAt,
    string Detection,
    float DataCompletenessPct);
