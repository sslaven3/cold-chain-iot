namespace Cargo.Tests;

/// <summary>
/// TODO (Nov 25, Leo): unit tests for ExcursionDetector. Cases to cover:
///   - All readings in range: no excursion.
///   - Heat run and freeze run: one excursion each, with the right start, end, and peak.
///   - Reading exactly on a limit (decide and document which side it falls on).
///   - Back in range, then out again: two excursions.
///   - Readings supplied out of arrival order: same result, by event_time.
///   - Null probe value: not treated as in range.
/// </summary>
public class ExcursionDetectorTests
{
}
