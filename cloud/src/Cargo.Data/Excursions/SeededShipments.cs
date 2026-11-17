namespace Cargo.Data.Excursions;

/// <summary>
/// Development seed shipments excluded from automated
/// excursion processing to preserve demo scenarios.
/// Keep synchronized with db/seed/dev_seed.sql.
/// </summary>
public static class SeededShipments
{
    public static bool Contains(string shipmentId)
    {
        return shipmentId is
            "SHIP-0001" or
            "SHIP-0002" or
            "SHIP-0003" or
            "SHIP-0004" or
            "SHIP-0005" or
            "SHIP-0006" or
            "SHIP-0007" or
            "SHIP-0008" or
            "SHIP-0009" or
            "SHIP-0010";
    }
}
