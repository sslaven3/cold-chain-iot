namespace Cargo.Data.Models;

/// <summary>
/// TODO (Nov 11, Leo): add the fields from `Reading` in web/src/api/types.ts.
/// Use DateTime for timestamptz columns (see the note in Truck.cs).
/// </summary>
public sealed record Reading(
    string? ShipmentId,
    string? LinkedBy,
    string TruckId,
    string BootId,
    long Seq,
    DateTime EventTime,
    DateTime SentTime,
    DateTime ReceivedAt,
    bool Buffered,
    float?[] CargoTempC,
    float? AmbientTempC,
    float? HumidityPct,
    float? LightLux,
    float? ShockG,
    bool DoorOpen,
    double? Lat,
    double? Lon,
    float? SpeedKph,
    float? Heading,
    float? BatteryPct,
    float? RssiDbm,
    int? BufferDepth
    );
