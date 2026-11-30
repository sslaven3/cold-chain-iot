using System.Text.RegularExpressions;
using Cargo.Data.Models;
using Cargo.Data.Repositories;
using Cargo.Data.Timelines;

namespace Cargo.Api.Endpoints;

/// <summary>
/// Shipment endpoints. See contracts/api-draft.md.
///   - GET /api/shipments returns ShipmentSummary[]: newest departure first, scheduled on top.
///   - GET /api/shipments/{id} returns ShipmentDetail, or 404.
///   - GET /api/shipments/{id}/timeline returns its 5-minute bands and 1-minute series,
///     computed on the server (TimelineBuilder), or 404.
///   - POST /api/shipments creates a scheduled shipment (201, verdict Pending). Optional
///     departedAt and arrivedAt record a trip that already happened in one step.
///   - POST /api/shipments/{id}/depart and /arrive set departedAt and arrivedAt.
///     The body is optional: { "at": "...Z" } for scenarios on past dates, default now.
///   - POST /api/shipments/{id}/reviews records a reviewer's outcome on an arrived shipment
///     (201). Reviews are append-only; the latest outcome is the shipment's reviewOutcome.
/// The POST endpoints need the X-Api-Key write key (WriteKeyFilter): 401 without it,
/// 403 when the server has none configured.
/// Input errors are 400 with a ValidationProblem keyed by field. A missing shipment is 404.
/// A change that conflicts with the shipment's state or its truck is 409.
/// </summary>
public static partial class ShipmentEndpoints
{
    /// <summary>How far in the future a depart or arrive time may be (clock skew).</summary>
    private static readonly TimeSpan FutureSkew = TimeSpan.FromMinutes(5);

    private static readonly string[] ContainerTypes = ["can", "bottle", "keg"];

    private static readonly string[] ReviewOutcomeValues =
        [ReviewOutcomes.ConcernFound, ReviewOutcomes.NoConcernFound, ReviewOutcomes.NotEnoughInformation];

    private const int MaxReviewerLength = 64;
    private const int MaxNotesLength = 2000;

    public static RouteGroupBuilder MapShipmentEndpoints(
        this RouteGroupBuilder api)
    {
        var shipments = api.MapGroup("/shipments")
            .WithTags("Shipments");

        shipments.MapGet("/", async (
            ShipmentRepository repo,
            CancellationToken ct) =>
        {
            var data = await repo.ListAsync(ct);
            return Results.Ok(data);
        })
        .WithName("ListShipments");


        shipments.MapGet("/{id}", async (
            string id,
            ShipmentRepository repo,
            CancellationToken ct) =>
        {
            var shipment = await repo.GetByIdAsync(id, ct);

            return shipment is null
                ? Results.NotFound()
                : Results.Ok(shipment);
        })
        .WithName("GetShipmentById");


        shipments.MapGet("/{id}/timeline", async (
            string id,
            ShipmentRepository shipmentRepo,
            ReadingRepository readingRepo,
            CancellationToken ct) =>
        {
            var shipment = await shipmentRepo.GetByIdAsync(id, ct);
            if (shipment is null)
                return Results.NotFound();

            // A scheduled shipment has no window, so there's nothing to read.
            var readings = shipment.DepartedAt is null
                ? []
                : await readingRepo.ListByShipmentAsync(
                    id, truckId: null, from: shipment.DepartedAt, to: shipment.ArrivedAt,
                    limit: 0, ct, ascending: true, all: true);

            return Results.Ok(TimelineBuilder.Build(
                shipment.ShipmentId, shipment.DepartedAt, shipment.ArrivedAt,
                shipment.Excursions, readings, DateTime.UtcNow));
        })
        .WithName("GetShipmentTimeline");


        shipments.MapPost("/", async (
            NewShipment body,
            ShipmentRepository repo,
            CancellationToken ct) =>
        {
            var errors = Validate(body);
            if (errors.Count > 0)
                return Results.ValidationProblem(errors);

            var shipment = body with
            {
                ShipmentId = string.IsNullOrWhiteSpace(body.ShipmentId)
                    ? NewShipmentId()
                    : body.ShipmentId.Trim(),
            };

            var result = await repo.CreateAsync(shipment, ct);

            return result switch
            {
                ShipmentChange.Done => Results.Created(
                    $"/api/shipments/{shipment.ShipmentId}",
                    await repo.GetByIdAsync(shipment.ShipmentId!, ct)),
                ShipmentChange.DuplicateId => Conflict(
                    $"Shipment {shipment.ShipmentId} already exists."),
                ShipmentChange.UnknownProfile => FieldError(
                    "profileId", $"Unknown product profile '{body.ProfileId}'."),
                ShipmentChange.UnknownCarrier => FieldError(
                    "carrierId", $"Unknown carrier '{body.CarrierId}'."),
                ShipmentChange.UnknownTruck => FieldError(
                    "truckId", $"Unknown truck '{body.TruckId}'."),
                ShipmentChange.TruckBusy => Conflict(
                    $"Truck {body.TruckId} is carrying another shipment during that trip. " +
                    "A truck can carry one shipment at a time."),
                _ => throw new InvalidOperationException($"Unexpected result {result}."),
            };
        })
        .WithName("CreateShipment")
        .RequireWriteKey();


        shipments.MapPost("/{id}/depart", async (
            string id,
            ShipmentTimeRequest? body,
            ShipmentRepository repo,
            CancellationToken ct) =>
        {
            if (TimeError("at", body?.At) is { } error)
                return error;

            var result = await repo.DepartAsync(id, ToUtc(body?.At), ct);

            return result switch
            {
                ShipmentChange.Done => Results.Ok(await repo.GetByIdAsync(id, ct)),
                ShipmentChange.NotFound => Results.NotFound(),
                ShipmentChange.AlreadyDeparted => Conflict(
                    $"Shipment {id} has already departed."),
                ShipmentChange.TruckBusy => Conflict(
                    $"Shipment {id}'s truck is carrying another shipment at that time. " +
                    "A truck can carry one shipment at a time."),
                _ => throw new InvalidOperationException($"Unexpected result {result}."),
            };
        })
        .WithName("DepartShipment")
        .RequireWriteKey();


        shipments.MapPost("/{id}/arrive", async (
            string id,
            ShipmentTimeRequest? body,
            ShipmentRepository repo,
            CancellationToken ct) =>
        {
            if (TimeError("at", body?.At) is { } error)
                return error;

            var result = await repo.ArriveAsync(id, ToUtc(body?.At), ct);

            return result switch
            {
                ShipmentChange.Done => Results.Ok(await repo.GetByIdAsync(id, ct)),
                ShipmentChange.NotFound => Results.NotFound(),
                ShipmentChange.NotDeparted => Conflict(
                    $"Shipment {id} hasn't departed yet."),
                ShipmentChange.AlreadyArrived => Conflict(
                    $"Shipment {id} has already arrived."),
                ShipmentChange.ArrivalBeforeDeparture => FieldError(
                    "at", "The arrival time is before the departure time."),
                _ => throw new InvalidOperationException($"Unexpected result {result}."),
            };
        })
        .WithName("ArriveShipment")
        .RequireWriteKey();


        shipments.MapPost("/{id}/reviews", async (
            string id,
            NewReview body,
            ShipmentRepository repo,
            CancellationToken ct) =>
        {
            var reviewer = body.Reviewer?.Trim() ?? "";
            var notes = string.IsNullOrWhiteSpace(body.Notes) ? null : body.Notes.Trim();
            var errors = new Dictionary<string, string[]>();

            if (!ReviewOutcomeValues.Contains(body.Outcome))
                errors["outcome"] = [$"Must be one of: {string.Join(", ", ReviewOutcomeValues)}."];
            if (reviewer.Length is 0 or > MaxReviewerLength)
                errors["reviewer"] = [$"Who reviewed it: 1 to {MaxReviewerLength} characters."];
            if (notes is { Length: > MaxNotesLength })
                errors["notes"] = [$"At most {MaxNotesLength} characters."];
            if (errors.Count > 0)
                return Results.ValidationProblem(errors);

            var result = await repo.AddReviewAsync(id, body.Outcome!, reviewer, notes, ct);

            return result switch
            {
                ReviewResult.Done => Results.Created(
                    $"/api/shipments/{id}", await repo.GetByIdAsync(id, ct)),
                ReviewResult.NotFound => Results.NotFound(),
                ReviewResult.NotArrived => Conflict(
                    $"Shipment {id} hasn't arrived yet. Review it once its trip is over."),
                _ => throw new InvalidOperationException($"Unexpected result {result}."),
            };
        })
        .WithName("ReviewShipment")
        .RequireWriteKey();


        return api;
    }

    /// <summary>Field-level checks that don't need the database.</summary>
    internal static Dictionary<string, string[]> Validate(NewShipment s)
    {
        var errors = new Dictionary<string, string[]>();

        if (!string.IsNullOrWhiteSpace(s.ShipmentId) && !ShipmentIdPattern().IsMatch(s.ShipmentId.Trim()))
            errors["shipmentId"] = ["Use 1 to 64 letters, digits, '.', '_', or '-'."];

        Required(errors, "batchId", s.BatchId);
        Required(errors, "beerName", s.BeerName);
        Required(errors, "brewer", s.Brewer);
        Required(errors, "profileId", s.ProfileId);
        Required(errors, "carrierId", s.CarrierId);
        Required(errors, "truckId", s.TruckId);

        if (!ContainerTypes.Contains(s.ContainerType))
            errors["containerType"] = ["Must be 'can', 'bottle', or 'keg'."];

        Place(errors, "origin", s.Origin);
        Place(errors, "destination", s.Destination);

        // A completed trip: both times name their zone, aren't in the future, and the
        // arrival can't come first. An arrival needs a departure.
        foreach (var (field, at) in new[] { ("departedAt", s.DepartedAt), ("arrivedAt", s.ArrivedAt) })
        {
            if (TimeMessage(at) is { } message)
                errors[field] = [message];
        }
        if (s.ArrivedAt is not null && s.DepartedAt is null)
            errors["arrivedAt"] = ["Needs departedAt too."];
        else if (s.ArrivedAt is { } arrived && s.DepartedAt is { } departed
                 && !errors.ContainsKey("departedAt") && !errors.ContainsKey("arrivedAt")
                 && arrived.ToUniversalTime() < departed.ToUniversalTime())
            errors["arrivedAt"] = ["Can't be before departedAt."];

        return errors;
    }

    private static void Required(Dictionary<string, string[]> errors, string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            errors[field] = ["Required."];
    }

    private static void Place(Dictionary<string, string[]> errors, string field, NewPlace? place)
    {
        if (place is null)
        {
            errors[field] = ["Required."];
            return;
        }

        Required(errors, $"{field}.name", place.Name);

        if (place.Lat is < -90 or > 90)
            errors[$"{field}.lat"] = ["Must be between -90 and 90."];
        if (place.Lon is < -180 or > 180)
            errors[$"{field}.lon"] = ["Must be between -180 and 180."];
    }

    /// <summary>
    /// A depart or arrive time must name its time zone ("Z" or an offset), and can't be
    /// more than a few minutes in the future.
    /// </summary>
    private static IResult? TimeError(string field, DateTime? at) =>
        TimeMessage(at) is { } message ? FieldError(field, message) : null;

    private static string? TimeMessage(DateTime? at)
    {
        if (at is null)
            return null;

        if (at.Value.Kind == DateTimeKind.Unspecified)
            return "Include a time zone, for example 2026-11-30T14:00:00Z.";

        if (at.Value.ToUniversalTime() > DateTime.UtcNow + FutureSkew)
            return "Can't be in the future.";

        return null;
    }

    private static DateTime? ToUtc(DateTime? at) => at?.ToUniversalTime();

    private static string NewShipmentId() =>
        $"SHIP-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

    private static IResult FieldError(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Conflict(string detail) =>
        Results.Problem(detail, statusCode: StatusCodes.Status409Conflict);

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex ShipmentIdPattern();
}
