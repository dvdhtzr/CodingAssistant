using CodingAssistant.Application.Activity;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>An owner's request to disposition one shared issue. Rationale is free text; OwnerAuthorized is set by the host.</summary>
public sealed record IssueDispositionCommand(string IssueId, string Rationale, int ExpectedRevision, bool OwnerAuthorized);

/// <summary>The HTTP body for an owner disposition. The issue ID comes from the route.</summary>
public sealed record RecordIssueDispositionRequest(string Rationale, int ExpectedRevision, bool OwnerAuthorized);

/// <summary>Reads an issue and its disposition history, and appends one revision. Concurrency is enforced by the store.</summary>
public interface IIssueDispositionStore
{
    Task<EngineeringIssue?> FindIssueAsync(ProjectId project, string issueId, CancellationToken cancellation);

    Task<IReadOnlyList<IssueDispositionRecord>> HistoryAsync(ProjectId project, string issueId,
        CancellationToken cancellation);

    Task AppendAsync(ProjectId project, IssueDispositionRecord record, CancellationToken cancellation);
}

/// <summary>
/// Records an owner disposition for a static architecture or maintainability issue. Eligibility is decided by
/// <see cref="IssueDispositionPolicy"/>; no model or agent dependency is taken. A refusal writes nothing.
/// </summary>
public sealed class IssueDispositionService(IIssueDispositionStore store, IActivityNotifier notifier)
{
    public const string OwnerActor = "owner";

    public async Task<IssueDispositionRecord> DisposeAsync(ProjectId project, IssueDispositionCommand command,
        CancellationToken cancellation)
    {
        if (!command.OwnerAuthorized)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var issue = await store.FindIssueAsync(project, command.IssueId, cancellation) ??
            throw new DomainException(ErrorCode.NotFound);

        var decision = IssueDispositionPolicy.Evaluate(issue, new IssueDispositionRequest(command.Rationale, OwnerActor));
        if (!decision.Eligible)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var history = await store.HistoryAsync(project, issue.Id, cancellation);
        var revision = IssueDispositionLedger.NextRevision(history, command.ExpectedRevision);
        var record = new IssueDispositionRecord(issue.Id, revision, "Dispose", command.Rationale.Trim(), OwnerActor,
            IssueDispositionState.ReferencesDigest(issue));

        await store.AppendAsync(project, record, cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
        return record;
    }
}
