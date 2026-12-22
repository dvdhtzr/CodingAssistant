using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Jobs;

public sealed partial class JobRunner
{
    /// <summary>
    /// Runs the step that was saved as pending together with the job's success. During shutdown it stays pending,
    /// and the next startup records it as stopped. It is never retried, so it cannot start twice.
    /// </summary>
    private async Task RunNextStepAsync(Job job, CancellationToken stopping)
    {
        if (stopping.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await _handlers[job.Kind].AfterSucceededAsync(Context(job), stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            // The committed result remains authoritative; only the step after it stopped.
            LogNextStepFailed(error, job.Kind, job.Id.Value);
            var reason = error is DomainException domain ? domain.Error.Code : ErrorCode.InternalError.Code;
            if (await store.EndNextStepAsync(job.Id, JobNextStep.Stopped,
                JobActivity.NextStepStopped(job, reason, clock.GetUtcNow()), CancellationToken.None))
            {
                await NotifyAsync(job);
            }

            return;
        }

        await store.EndNextStepAsync(job.Id, JobNextStep.Done, null, CancellationToken.None);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The step after {Kind} job {JobId} failed; the job result is kept")]
    private partial void LogNextStepFailed(Exception exception, string kind, string jobId);
}
