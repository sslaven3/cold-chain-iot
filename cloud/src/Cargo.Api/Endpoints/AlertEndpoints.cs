using Cargo.Data.Models;
using Cargo.Data.Repositories;

namespace Cargo.Api.Endpoints;

/// <summary>
/// Alert endpoints. See contracts/api-draft.md.
///   - GET /api/alerts?shipmentId=&amp;unacknowledged=&amp;limit= returns Alert[], newest first.
///     limit is 1 to 500 (default 100).
///   - POST /api/alerts/{id}/acknowledge with { "by": "name" } marks it acknowledged and
///     writes an audit_log entry. Needs the write key (WriteKeyFilter). 404 for an
///     unknown alert, 409 when it was already acknowledged.
/// </summary>
public static class AlertEndpoints
{
    private const int DefaultLimit = 100;
    private const int MaxLimit = 500;
    private const int MaxNameLength = 64;

    public static RouteGroupBuilder MapAlertEndpoints(this RouteGroupBuilder api)
    {
        var alerts = api.MapGroup("/alerts").WithTags("Alerts");

        alerts.MapGet("/", async (
            string? shipmentId,
            bool? unacknowledged,
            int? limit,
            AlertRepository repo,
            CancellationToken ct) =>
        {
            if (limit is < 1 or > MaxLimit)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["limit"] = [$"Must be between 1 and {MaxLimit}."],
                });
            }

            var data = await repo.ListAsync(
                string.IsNullOrWhiteSpace(shipmentId) ? null : shipmentId,
                unacknowledged ?? false,
                limit ?? DefaultLimit,
                ct);

            return Results.Ok(data);
        })
        .WithName("ListAlerts");


        alerts.MapPost("/{id:long}/acknowledge", async (
            long id,
            AcknowledgeRequest? body,
            AlertRepository repo,
            CancellationToken ct) =>
        {
            var by = body?.By?.Trim();
            if (string.IsNullOrEmpty(by) || by.Length > MaxNameLength)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["by"] = [$"Who acknowledged it: 1 to {MaxNameLength} characters."],
                });
            }

            var result = await repo.AcknowledgeAsync(id, by, ct);

            return result switch
            {
                AcknowledgeResult.Done => Results.Ok(await repo.GetByIdAsync(id, ct)),
                AcknowledgeResult.NotFound => Results.NotFound(),
                AcknowledgeResult.AlreadyAcknowledged => Results.Problem(
                    $"Alert {id} was already acknowledged.",
                    statusCode: StatusCodes.Status409Conflict),
                _ => throw new InvalidOperationException($"Unexpected result {result}."),
            };
        })
        .WithName("AcknowledgeAlert")
        .RequireWriteKey();


        return api;
    }
}
