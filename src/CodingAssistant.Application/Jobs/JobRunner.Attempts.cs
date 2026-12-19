using CodingAssistant.Domain.Jobs;

namespace CodingAssistant.Application.Jobs;

public sealed partial class JobRunner
{
    private async Task<bool> TryStartAsync(Job job, CancellationToken cancellation)
    {
        await _transitions.WaitAsync(CancellationToken.None);
        try
        {
            var current = await store.FindAsync(job.Id, CancellationToken.None);
            if (current is not { State: JobState.Queued } || current.Attempt != job.Attempt)
            {
                return false;
            }

            cancellation.ThrowIfCancellationRequested();
            job.Admit(clock.GetUtcNow());
            job.Start(clock.GetUtcNow());
            await PersistAsync(job);
            return true;
        }
        finally
        {
            _transitions.Release();
        }
    }

    private async Task<bool> PublishOutcomeAsync(Job job)
    {
        await _transitions.WaitAsync(CancellationToken.None);
        try
        {
            _running.TryRemove(job.Id, out _);
            var current = await store.FindAsync(job.Id, CancellationToken.None);
            if (current is null)
            {
                return false;
            }

            if (current.IsTerminal || current.State == JobState.Interrupted)
            {
                Complete(current);
                return false;
            }

            // The claim/start/outcome transitions and recovery share this lock. Never publish
            // a result over a stopped attempt or a different durable attempt.
            if (current.Attempt != job.Attempt ||
                current.State is not (JobState.Queued or JobState.Running))
            {
                return false;
            }

            await PersistAsync(job);
            return true;
        }
        finally
        {
            _transitions.Release();
        }
    }
}
