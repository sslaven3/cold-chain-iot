namespace Cargo.Data.Models;

/// <summary>
/// String values must match the CHECK constraints in db/migrations/V001__schema_v1.sql.
/// SENG564 rule: never report a false "safe". Missing data is Incomplete, not Not Flagged.
/// </summary>
public static class Verdicts
{
    public const string Pending = "Pending";
    public const string NotFlagged = "Not Flagged";
    public const string Flagged = "Flagged";
    public const string Incomplete = "Incomplete / Unable to Verify";
    public const string FlaggedIncomplete = "Flagged + Incomplete";
}

public static class ReviewOutcomes
{
    public const string ConcernFound = "Concern Found";
    public const string NoConcernFound = "No Concern Found";
    public const string NotEnoughInformation = "Not Enough Information";
}

public static class ExcursionTypes
{
    public const string Heat = "heat";
    public const string Freeze = "freeze";
    public const string Light = "light";
    public const string Shock = "shock";
}
