
using Cargo.Data.Excursions;
using Cargo.Data.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Cargo.Processor;

public sealed class ProcessorWorker(
    ILogger<ProcessorWorker> logger,
    IServiceScopeFactory scopeFactory) : BackgroundService
{
    private static readonly TimeSpan PollInterval =
        TimeSpan.FromSeconds(15);

    // Shipments whose last evaluation failed. They are retried every
    // cycle, even without new readings, until they succeed.
    private readonly HashSet<string> retry = [];

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Excursion processor started.");

        // Evaluate existing non-seeded telemetry on startup.
        // Subsequent evaluations use a rolling watermark.
        var lastProcessed = DateTimeOffset.UnixEpoch;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var cutoff = DateTimeOffset.UtcNow;

                await EvaluateAsync(
                    lastProcessed,
                    cutoff,
                    stoppingToken);

                // Advance only after successful evaluation.
                lastProcessed = cutoff;
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Excursion evaluation failed. Will retry.");
            }

            try
            {
                await Task.Delay(
                    PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        logger.LogInformation(
            "Excursion processor stopped.");
    }

    private async Task EvaluateAsync(
        DateTimeOffset since,
        DateTimeOffset until,
        CancellationToken ct)
    {
        await using var scope =
            scopeFactory.CreateAsyncScope();

        var shipmentRepo = scope.ServiceProvider
            .GetRequiredService<ShipmentRepository>();

        var readingRepo = scope.ServiceProvider
            .GetRequiredService<ReadingRepository>();

        var excursionRepo = scope.ServiceProvider
            .GetRequiredService<ExcursionRepository>();

        var detector = new ExcursionDetector();

        // A small overlap reduces the chance of missing
        // readings committed near a polling boundary.
        var updated = await readingRepo
            .ListUpdatedShipmentIdsAsync(
                since.AddMinutes(-1),
                until,
                ct);

        // Departing or arriving changes the verdict window even when no new
        // readings arrive (an arrived shipment must leave Pending).
        var lifecycleChanged = await shipmentRepo
            .ListLifecycleChangedIdsAsync(
                since.AddMinutes(-1),
                until,
                ct);

        var shipmentIds = updated
            .Union(lifecycleChanged)
            .Union(retry)
            .ToList();

        foreach (var shipmentId in shipmentIds)
        {
            ct.ThrowIfCancellationRequested();

            // One bad shipment (bad profile data, a transient database
            // error) must not stop the others from being evaluated.
            try
            {
                await EvaluateShipmentAsync(
                    shipmentId,
                    until,
                    shipmentRepo,
                    readingRepo,
                    excursionRepo,
                    detector,
                    ct);

                retry.Remove(shipmentId);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                retry.Add(shipmentId);
                logger.LogError(
                    ex,
                    "Evaluating {ShipmentId} failed. Will retry next cycle.",
                    shipmentId);
            }
        }

        await TrackCoverageAsync(scope.ServiceProvider, since, ct);

        logger.LogDebug(
            "Evaluation cycle complete. " +
            "{ShipmentCount} shipments evaluated.",
            shipmentIds.Count);
    }

    /// <summary>
    /// Coverage gaps and offline alerts (CoverageGapRepository). A failure here is logged
    /// and doesn't stop the cycle: the next cycle re-scans the last few minutes anyway.
    /// </summary>
    private async Task TrackCoverageAsync(
        IServiceProvider services,
        DateTimeOffset since,
        CancellationToken ct)
    {
        var gaps = services.GetRequiredService<CoverageGapRepository>();
        var now = DateTimeOffset.UtcNow;

        try
        {
            int found = await gaps.DetectAsync(since, now, ct);
            var (backfilled, lost) = await gaps.ResolveAsync(now, ct);
            int offline = await gaps.RaiseOfflineAlertsAsync(since, now, ct);

            if (found + backfilled + lost + offline > 0)
            {
                logger.LogInformation(
                    "Coverage: {Found} new gaps, {Backfilled} backfilled, {Lost} lost, " +
                    "{Offline} offline alerts.",
                    found, backfilled, lost, offline);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Coverage-gap tracking failed. Will retry next cycle.");
        }
    }

    private async Task EvaluateShipmentAsync(
        string shipmentId,
        DateTimeOffset now,
        ShipmentRepository shipmentRepo,
        ReadingRepository readingRepo,
        ExcursionRepository excursionRepo,
        ExcursionDetector detector,
        CancellationToken ct)
    {
        var shipment = await shipmentRepo
            .GetByIdAsync(shipmentId, ct);

        if (shipment is null)
            return;

        var samples = await readingRepo
            .ListTemperatureSamplesByShipmentAsync(
                shipmentId, ct);

        var detected = detector.Detect(
            samples,
            shipment.Profile.MinTempC,
            shipment.Profile.MaxTempC);

        // Completeness covers the whole shipment window (departure to
        // arrival, or now while in transit), so a truck that went silent
        // at the start or end doesn't score 100%.
        var shipmentStart = Utc(shipment.DepartedAt)
            ?? samples.FirstOrDefault()?.EventTime
            ?? now;

        var shipmentEnd = Utc(shipment.ArrivedAt) ?? now;

        var completeness =
            DataCompletenessCalculator.Calculate(
                samples, shipmentStart, shipmentEnd);

        // Each excursion gets the completeness of its own window. An open
        // excursion runs to the end of the shipment window.
        await excursionRepo.ReconcileAsync(
            shipmentId,
            shipment.TruckId,
            detected,
            e => DataCompletenessCalculator.Calculate(
                samples,
                e.StartedAt,
                e.EndedAt ?? shipmentEnd),
            ct);

        var verdict = VerdictCalculator.Calculate(
            detected,
            samples,
            Utc(shipment.DepartedAt),
            Utc(shipment.ArrivedAt),
            now);

        bool verdictChanged = await shipmentRepo.UpdateVerdictAsync(
            shipmentId, verdict.Verdict, verdict.FlagTypes, ct);

        if (verdictChanged)
        {
            logger.LogInformation(
                "Verdict for {ShipmentId} is now {Verdict} ({FlagTypes}).",
                shipmentId,
                verdict.Verdict,
                string.Join(", ", verdict.FlagTypes));
        }

        logger.LogInformation(
            "Evaluated {ShipmentId}: " +
            "{ReadingCount} readings, " +
            "{ExcursionCount} excursions, " +
            "{Completeness:F1}% completeness.",
            shipmentId,
            samples.Count,
            detected.Count,
            completeness);
    }

    private static DateTimeOffset? Utc(DateTime? value) =>
        value is null
            ? null
            : new DateTimeOffset(
                DateTime.SpecifyKind(value.Value, DateTimeKind.Utc));
}
