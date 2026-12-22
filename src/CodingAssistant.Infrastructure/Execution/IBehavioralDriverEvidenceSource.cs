using CodingAssistant.Application.Execution;
using CodingAssistant.Infrastructure.Persistence;

namespace CodingAssistant.Infrastructure.Execution;

// Explicit host-only configuration. Never accepts pin sets, receipt bytes or assertions from HTTP.
// Default absence fails closed; this is not native session enrollment or an execution adapter.
internal interface IBehavioralDriverEvidenceSource
{
    Task<BehavioralDriverSnapshot> CaptureAsync(AppDbContext context, string evaluatorSha256, CancellationToken cancellation);
}

internal sealed class BehavioralDriverSnapshot(BehavioralDriverBinding binding, Action<AppDbContext> verify,
    Action release) : IDisposable
{
    internal BehavioralDriverBinding Binding { get; } = binding;

    internal void RequireFor(AppDbContext context) => verify(context);

    public void Dispose() => release();
}
