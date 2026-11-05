namespace Cargo.Data.Excursions;

/// <summary>
/// TODO (Nov 18, Leo): the excursion rule as plain code with no database access, so it can
/// be unit tested. It lives in Cargo.Data because Cargo.Ingest, Cargo.Processor, and
/// Cargo.Tests can all reach it. Where it runs is still open (decision due Nov 11, doc
/// section 13). Move it if you prefer.
///
/// Rule, from docs/architecture-and-plan.md section 5:
///   - Cargo temperature above the heat limit or below the freeze limit.
///   - A run of consecutive out-of-range readings is one excursion.
///   - Order by event_time, never arrival, so buffered readings are checked the same way.
///   - A null probe value is a probe fault, never a safe reading.
/// Minimum-duration limits and degree-minutes are stretch. The TODO in ProcessorWorker.cs
/// predates the scope reduction, so section 5 wins where they differ.
/// </summary>
public sealed class ExcursionDetector
{
}
