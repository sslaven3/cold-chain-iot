namespace Cargo.Data.Repositories;

/// <summary>
/// TODO (Nov 18, Leo): store detected excursions and list them by shipment. Late readings
/// can extend an excursion, so decide how a re-run avoids storing it twice.
/// detection and data_completeness_pct are NOT NULL (V001__schema_v1.sql).
/// </summary>
public sealed class ExcursionRepository
{
}
