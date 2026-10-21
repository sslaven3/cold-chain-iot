using Cargo.Data.Repositories;

namespace Cargo.Api.Endpoints;

public static class TruckEndpoints
{
    public static RouteGroupBuilder MapTruckEndpoints(this RouteGroupBuilder api)
    {
        var trucks = api.MapGroup("/trucks").WithTags("Trucks");

        trucks.MapGet("/", (TruckRepository repo, CancellationToken ct) => repo.ListAsync(ct))
            .WithName("ListTrucks");

        return api;
    }
}
