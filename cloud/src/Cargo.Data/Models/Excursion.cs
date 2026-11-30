namespace Cargo.Data.Models;

/// <summary>
/// A stored excursion (the excursions table, V001 and V004/V005), as the API returns it.
/// Matches `Excursion` in web/src/api/types.ts. ExcursionTypes is in Verdicts.cs.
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
