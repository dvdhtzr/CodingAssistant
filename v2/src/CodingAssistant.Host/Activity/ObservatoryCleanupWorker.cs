using CodingAssistant.Application.Observatory;

namespace CodingAssistant.Host.Activity;

/// <summary>Optional lifecycle worker; never registered in normal production composition
/// before G1 qualification. At most one bounded transaction per tick, no catch-up queue.</summary>
internal sealed class ObservatoryCleanupWorker(IObservatoryRetention retention, ILogger<ObservatoryCleanupWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                _ = await retention.CleanupAsync(budget.Token);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Optional Observatory cleanup unavailable.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
