using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Coordination;

/// <summary>
/// Checks the complete retained intent history for a grant inside the caller's transaction.
/// This does not infer artifact readiness: each successor still needs its exact Host-derived
/// predecessor, current model and target operation admission. No replay or second use.
/// </summary>
public static class CoordinationHistory
{
    public static void RequireAvailable(CoordinationGrant grant, IReadOnlyList<CoordinationIntent> history,
        CoordinationIntentBinding candidate, DateTimeOffset now)
    {
        var binding = grant.RequireApproved(candidate.GrantRevision, candidate.GrantSha256, now);
        candidate.Require(binding);
        foreach (var entry in history)
        {
            _ = entry.Binding(grant);
        }

        if (history.Count >= binding.Operations.Length ||
            history.Select(i => i.Operation).Distinct().Count() != history.Count ||
            history.Select(i => i.JobId).Distinct(StringComparer.Ordinal).Count() != history.Count ||
            history.Any(i => i.State != CoordinationIntentState.Succeeded ||
                i.Operation == candidate.Operation || i.JobId == candidate.JobId))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var allowed = binding.Operations;
        var index = Array.IndexOf(allowed, candidate.Operation);
        if (index < 0 || history.Any(i => Array.IndexOf(allowed, i.Operation) >= index))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        // Planning may reuse existing exact, owner-approved artifacts at opt-in. A
        // source grant, however, must originate its own initial source and review chain.
        if (binding.Phase == CoordinationPhase.SourceAndReview)
        {
            foreach (var required in allowed.Take(Math.Min(index, 3)))
            {
                if (!history.Any(i => i.Operation == required))
                {
                    throw new DomainException(ErrorCode.DelegationNotAuthorized);
                }
            }
        }
    }

    public static void RequireNoPending(CoordinationGrant grant, IReadOnlyList<CoordinationIntent> history)
    {
        foreach (var entry in history)
        {
            _ = entry.Binding(grant);
        }

        if (history.Any(i => i.State != CoordinationIntentState.Succeeded) ||
            history.Select(i => i.Operation).Distinct().Count() != history.Count ||
            history.Select(i => i.JobId).Distinct(StringComparer.Ordinal).Count() != history.Count)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }
}
