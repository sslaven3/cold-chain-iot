namespace Cargo.Data.Models;

/// <summary>
/// The editable fields of a shipment, for POST /api/shipments. The verdict starts as
/// Pending. ShipmentId is optional; one is generated when it's missing.
/// DepartedAt and ArrivedAt are optional, to record a trip that already happened (scenario
/// replays on past dates): set together, the trip is never open-ended, so it can't overlap
/// the truck's later trips the way a past departure without an arrival would. For a live
/// trip, leave them out and use /depart and /arrive.
/// </summary>
public sealed record NewShipment(
    string? ShipmentId,
    string? BatchId,
    string? BeerName,
    string? Brewer,
    string? ContainerType,
    string? PackagingMaterial,
    string? ProfileId,
    string? CarrierId,
    string? TruckId,
    NewPlace? Origin,
    NewPlace? Destination,
    DateTime? DepartedAt = null,
    DateTime? ArrivedAt = null);

public sealed record NewPlace(
    string? Name,
    string? Zip,
    double? Lat,
    double? Lon);

/// <summary>
/// Body of /depart and /arrive. At is optional and defaults to now. It's useful for
/// scenarios and replays that run on past dates.
/// </summary>
public sealed record ShipmentTimeRequest(DateTime? At);

/// <summary>The outcome of creating, departing, or arriving a shipment.</summary>
public enum ShipmentChange
{
    Done,
    NotFound,
    DuplicateId,
    UnknownProfile,
    UnknownCarrier,
    UnknownTruck,
    AlreadyDeparted,
    TruckBusy,
    NotDeparted,
    AlreadyArrived,
    ArrivalBeforeDeparture,
}
