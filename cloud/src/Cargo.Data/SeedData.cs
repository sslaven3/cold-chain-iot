namespace Cargo.Data;

/// <summary>
/// The dev seed (db/seed/dev_seed.sql) writes hand-made history: shipments with fixed
/// verdicts, excursions, gaps, alerts, and reviews. Processing must leave it alone, by two
/// rules:
///   - A seeded shipment has shipments.seeded = true (V010; the seed sets it). The
///     processor never changes its excursions or verdict.
///   - A seed boot's readings, events, gaps, and sessions have a boot_id matching
///     SeedBoots. Gap and offline tracking skip them.
/// </summary>
public static class SeedData
{
    /// <summary>LIKE pattern for the seed's boot ids (seed0001, seed0002, ...).</summary>
    public const string SeedBoots = "seed%";
}
