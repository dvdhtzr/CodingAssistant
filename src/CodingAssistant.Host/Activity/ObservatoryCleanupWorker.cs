using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;

namespace CodingAssistant.Host.Activity;

/// <summary>Optional lifecycle worker; registered only for qualified protected availability or isolated tests. At most one bounded transaction per interval, no catch-up queue.
/// A delay after completion prevents slow work from accumulating immediate follow-up ticks.</summary>
internal sealed partial class ObservatoryCleanupWorker : BackgroundService
{
    private readonly IObservatoryRetention _retention;
    private readonly ILogger<ObservatoryCleanupWorker> _logger;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _budget;

    public ObservatoryCleanupWorker(IObservatoryRetention retention, ILogger<ObservatoryCleanupWorker> logger)
        : this(retention, logger, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5))
    {
    }

    // Shorter timing only for deterministic isolated qualification; not configuration.
    internal ObservatoryCleanupWorker(IObservatoryRetention retention, ILogger<ObservatoryCleanupWorker> logger,
        TimeSpan interval, TimeSpan budget)
    {
        _retention = retention;
        _logger = logger;
        _interval = interval;
        _budget = budget;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using (var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                {
                    budget.CancelAfter(_budget);
                    try
                    {
                        _ = await _retention.CleanupAsync(budget.Token);
                    }
                    catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                    {
                        LogUnavailable(DomainException.CauseOf(exception));
                    }
                    catch (Exception) when (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                }

                await Task.Delay(_interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown during the inter-batch delay.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Optional Observatory cleanup unavailable: {Cause}")]
    private partial void LogUnavailable(string cause);
}
