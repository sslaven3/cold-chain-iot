namespace Cargo.Api.Endpoints;

/// <summary>
/// TODO (Nov 18, Leo): read-only shipment endpoints. See contracts/api-draft.md.
///   - GET /api/shipments returns ShipmentSummary[]: newest departure first, scheduled on top.
///   - GET /api/shipments/{id} returns ShipmentDetail, or 404 if it doesn't exist.
///     coverageGaps and reviews stay [] (stretch features).
///   - Call api.MapShipmentEndpoints() in Program.cs, and register ShipmentRepository
///     and ExcursionRepository in Cargo.Data's AddCargoData.
/// The POST endpoints are stretch. Shipments are loaded with SQL for now.
/// </summary>
public static class ShipmentEndpoints
{
    public static RouteGroupBuilder MapShipmentEndpoints(this RouteGroupBuilder api)
    {
        return api;
    }
}
