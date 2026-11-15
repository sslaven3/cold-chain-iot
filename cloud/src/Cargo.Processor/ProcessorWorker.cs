using Cargo.Data.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Cargo.Data.Excursions;

namespace Cargo.Processor;

/// <summary>
/// Turns stored readings into excursions, coverage gaps, verdicts and alerts.
///
/// TODO (Nov 11 sprint), per architecture doc section 5:
///   - LISTEN readings_ingested; mark the affected (truck, time range) windows dirty.
///   - Excursion rule: out of the product profile's range for >= allowed_minutes_out,
///     plus cumulative degree-minutes. Rules only, no ML.
///   - Gap detection on seq per (truck_id, boot_id); heartbeat silence + LWT = offline.
///     Neither is ever treated as safe.
///   - Late data landing in an already-evaluated window: recompute that shipment and
///     raise a retroactive alert labelled as such.
///   - Write verdicts with the SENG564 terms in Cargo.Data.Models.Verdicts.
/// </summary>
public sealed class ProcessorWorker(ILogger<ProcessorWorker> logger, IServiceScopeFactory scopeFactory) : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Starting read-only excursion evaluation.");

        try
        {
            await using var scope =
                scopeFactory.CreateAsyncScope();

            var shipmentRepo = scope.ServiceProvider
                .GetRequiredService<ShipmentRepository>();

            var readingRepo = scope.ServiceProvider
                .GetRequiredService<ReadingRepository>();

            var detector = new ExcursionDetector();

            var shipments =
                await shipmentRepo.ListAsync(stoppingToken);

            foreach (var summary in shipments)
            {
                stoppingToken.ThrowIfCancellationRequested();

                var shipment = await shipmentRepo.GetByIdAsync(
                    summary.ShipmentId, stoppingToken);

                if (shipment is null)
                    continue;

                var samples = await readingRepo
                    .ListTemperatureSamplesByShipmentAsync(
                        shipment.ShipmentId,
                        stoppingToken);

                var detected = detector.Detect(
                    samples,
                    shipment.Profile.MinTempC,
                    shipment.Profile.MaxTempC);

                logger.LogInformation(
                    "Shipment {ShipmentId}: {ReadingCount} readings, {ExcursionCount} detected excursions",
                    shipment.ShipmentId,
                    samples.Count,
                    detected.Count);

                foreach (var excursion in detected)
                {
                    logger.LogInformation(
                        "  {Type}: {Start} to {End}, peak {Peak:F2} C",
                        excursion.ExcursionType,
                        excursion.StartedAt,
                        excursion.EndedAt?.ToString() ?? "ongoing",
                        excursion.PeakValue);
                }
            }

            logger.LogInformation(
                "Read-only excursion evaluation complete.");
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        // Keep the hosted service alive until shutdown.
        try
        {
            await Task.Delay(
                Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}
