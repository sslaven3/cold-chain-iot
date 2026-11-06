namespace Cargo.Api.Endpoints;

/// <summary>
/// TODO (Nov 11, Leo): GET /api/readings?shipmentId=&amp;truckId=&amp;from=&amp;to=&amp;limit=
/// See contracts/api-draft.md. TruckEndpoints.cs and TruckRepository.cs show the pattern.
///   1. Fill in Cargo.Data.Models.Reading to match `Reading` in web/src/api/types.ts.
///   2. Add a read method to ReadingRepository. Order by event_time and cap with limit.
///   3. With shipmentId, query the shipment_readings view, not readings.shipment_id
///      (web/mocks/export.sql, mock.readings, has reference SQL).
///   4. Map the route below, then call api.MapReadingEndpoints() in Program.cs.
///   5. Return [] for no matches, not 404.
/// </summary>
public static class ReadingEndpoints
{
    public static RouteGroupBuilder MapReadingEndpoints(this RouteGroupBuilder api)
    {
        return api;
    }
}
