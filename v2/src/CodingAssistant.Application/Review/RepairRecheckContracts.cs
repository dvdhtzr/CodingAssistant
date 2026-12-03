using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

/// <summary>A finding that passed the deterministic gate, keyed by its original review identity.</summary>
public sealed record RepairRecheckItem(string ReviewId, int FindingIndex, string Path, string Severity, string Requirement,
    string Evidence, string Recommendation);

/// <summary>The Lead or QA role's bounded recheck of one origin's gated findings against the repaired files.</summary>
public sealed record RepairRecheckInput(ProjectId ProjectId, AgentRole Role, string Model, string ModelDigest, string ReferenceId,
    string Objective, IReadOnlyList<RepairRecheckItem> Items, IReadOnlyList<EngineeringSourceFile> Files);

public sealed record RepairRecheckVerdict(string ReviewId, int FindingIndex, string Verdict, string Rationale);

public interface IRepairRechecker
{
    Task<IReadOnlyList<RepairRecheckVerdict>> VerifyAsync(RepairRecheckInput input, CancellationToken cancellation);
}

public sealed record RepairRecheckRequest(bool OwnerAuthorized);

public sealed record RepairRecheckFindingView(string ReviewId, int FindingIndex, string Origin, string Path, string Gate,
    string Verdict, string State);

/// <summary>Recheck verdicts for one repair. Returned to the owner only: nothing here closes a finding.</summary>
public sealed record RepairRecheckView(string CycleId, IReadOnlyList<RepairRecheckFindingView> Findings);
