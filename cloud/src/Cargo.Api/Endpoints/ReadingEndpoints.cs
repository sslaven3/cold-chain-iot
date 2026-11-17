
using Cargo.Data.Repositories;

namespace Cargo.Api.Endpoints;

public static class ReadingEndpoints
{
    public static RouteGroupBuilder MapReadingEndpoints(
        this RouteGroupBuilder api)
    {
        var readings = api.MapGroup("/readings")
            .WithTags("Readings");

        readings.MapGet("/", async (
            ReadingRepository repo,
            string? shipmentId,
            string? truckId,
            DateTime? from,
            DateTime? to,
            int? limit,
            string? order,
            bool? all,
            CancellationToken ct) =>
        {
            const int defaultLimit = 100;
            const int maxLimit = 1000;

            int effectiveLimit = limit ?? defaultLimit;

            bool returnAll = all ?? false;

            // Validate sort order.
            string effectiveOrder =
                (order ?? "desc").ToLowerInvariant();

            if (effectiveOrder != "asc" &&
                effectiveOrder != "desc")
            {
                return Results.BadRequest(
                    "Order must be 'asc' or 'desc'.");
            }

            bool ascending = effectiveOrder == "asc";

            // Unbounded queries require a shipment ID.
            if (returnAll &&
                string.IsNullOrWhiteSpace(shipmentId))
            {
                return Results.BadRequest(
                    "'all=true' requires a shipmentId.");
            }

            // Avoid conflicting query parameters.
            if (returnAll && limit.HasValue)
            {
                return Results.BadRequest(
                    "'all=true' cannot be combined with 'limit'.");
            }

            // Apply existing limit validation.
            if (effectiveLimit < 1 ||
                effectiveLimit > maxLimit)
            {
                return Results.BadRequest(
                    $"Limit must be between 1 and {maxLimit}.");
            }

            // PostgreSQL timestamptz expects UTC values.
            if ((from.HasValue &&
                 from.Value.Kind != DateTimeKind.Utc) ||
                (to.HasValue &&
                 to.Value.Kind != DateTimeKind.Utc))
            {
                return Results.BadRequest(
                    "Timestamps must use UTC (for example, 2026-11-06T12:00:00Z).");
            }

            // Reject reversed time ranges.
            if (from.HasValue && to.HasValue &&
                from.Value > to.Value)
            {
                return Results.BadRequest(
                    "'from' must be earlier than or equal to 'to'.");
            }

            // Use the shipment view when a shipment ID is provided.
            if (!string.IsNullOrWhiteSpace(shipmentId))
            {
                var shipmentData = await repo.ListByShipmentAsync(
                    shipmentId,
                    truckId,
                    from,
                    to,
                    effectiveLimit,
                    ct,
                    ascending,
                    returnAll);

                return Results.Ok(shipmentData);
            }

            // Otherwise query the base readings table.
            var data = await repo.ListAsync(
                truckId,
                from,
                to,
                effectiveLimit,
                ct,
                ascending);

            return Results.Ok(data);
        })
        .WithName("ListReadings");

        return api;
    }
}
