namespace Cargo.Tests;

/// <summary>
/// TODO (Nov 25, Leo): integration tests against a real database. MigrationTests.cs shows
/// the Testcontainers setup. Cases to cover:
///   - A valid telemetry message is stored with every field intact.
///   - The same message twice stores one row, and the second insert affects 0 rows.
///   - A buffered replay keeps its original event_time.
///   - The new read queries return what was stored, in event_time order.
/// </summary>
[Trait("Category", "Integration")]
public class IngestPersistenceTests
{
}
