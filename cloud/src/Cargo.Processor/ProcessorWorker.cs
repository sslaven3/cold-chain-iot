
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
        var shipmentIds = await readingRepo
            .ListUpdatedShipmentIdsAsync(
                since.AddMinutes(-1),
                until,
                ct);

        foreach (var shipmentId in shipmentIds)
        {
            ct.ThrowIfCancellationRequested();

            var shipment = await shipmentRepo
                .GetByIdAsync(shipmentId, ct);

            if (shipment is null)
                continue;

            var samples = await readingRepo
                .ListTemperatureSamplesByShipmentAsync(
                    shipmentId, ct);

            var detected = detector.Detect(
                samples,
                shipment.Profile.MinTempC,
                shipment.Profile.MaxTempC);

            var completeness =
                DataCompletenessCalculator.Calculate(
                    samples);

            await excursionRepo.ReconcileAsync(
                shipmentId,
                shipment.TruckId,
                detected,
                completeness,
                ct);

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

        logger.LogDebug(
            "Evaluation cycle complete. " +
            "{ShipmentCount} shipments evaluated.",
            shipmentIds.Count);
    }
}
