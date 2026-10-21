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
public sealed class ProcessorWorker(ILogger<ProcessorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogWarning("cargo-processor is a skeleton: evaluation loop not implemented yet.");
        await Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => { });
    }
}
