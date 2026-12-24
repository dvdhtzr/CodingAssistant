using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Benchmark;

/// <summary>
/// How one judged thing ended. Every one of these is terminal and is preserved as itself: a blocked
/// criterion is not a failure, a timeout is not a failure, and neither is ever averaged into a pass.
/// </summary>
public enum BenchmarkOutcome
{
    Pass = 0,
    Fail = 1,

    /// <summary>No applicable qualified evidence could be produced. Never inferred to be a pass.</summary>
    Blocked = 2,

    /// <summary>The run hit a declared ceiling. The attempt still counts in the denominator.</summary>
    Timeout = 3,

    /// <summary>The run or its evidence broke the protocol, so nothing about quality was learned.</summary>
    ProtocolError = 4,
}

/// <summary>
/// What one trial spent. Tokens come from the rounds the host recorded for it and repair attempts from
/// the attempts ancestral to its run; both are nullable because a figure the host did not record is
/// absent, not zero. <see cref="BenchmarkEffort.Of"/> is the only thing that totals them, and it keeps
/// that distinction: a total over rounds that did not all report is not a total.
/// </summary>
public sealed record BenchmarkEffort(int InferenceCalls, int ElapsedSeconds, int? PromptTokens,
    int? CompletionTokens, int? RepairAttempts)
{
    /// <summary>Tokens of both kinds, when both are recorded.</summary>
    public int? Tokens => PromptTokens is { } prompt && CompletionTokens is { } completion
        ? prompt + completion
        : null;

    /// <summary>
    /// The effort of a trial whose rounds reported what they reported. A round with no token count
    /// makes the whole total absent, because a sum that silently skips a round reads as a measurement
    /// of the whole trial when it is a measurement of part of one.
    /// </summary>
    public static BenchmarkEffort Of(int inferenceCalls, int elapsedSeconds,
        IReadOnlyList<(int? Prompt, int? Completion)> rounds, int? repairAttempts)
    {
        ArgumentNullException.ThrowIfNull(rounds);
        var complete = rounds.Count > 0 && rounds.All(round => round is { Prompt: >= 0, Completion: >= 0 });
        return new BenchmarkEffort(inferenceCalls, elapsedSeconds,
            complete ? rounds.Sum(round => round.Prompt!.Value) : null,
            complete ? rounds.Sum(round => round.Completion!.Value) : null,
            repairAttempts is >= 0 ? repairAttempts : null);
    }
}

/// <summary>
/// One trial: a case, in one arm, at one repeat, against one pinned model. The arm must be one the
/// cohort declared, because a trial in an undeclared arm cannot be paired with anything.
/// </summary>
public sealed record BenchmarkRun(string RunId, string CohortSha256, int Revision, string CaseId,
    BenchmarkArm Arm, int Repeat, int Order, string ModelDigest, string ArtifactSha256, string ProjectId,
    int InferenceCalls, int ElapsedSeconds, BenchmarkOutcome? Terminal = null, int? PromptTokens = null,
    int? CompletionTokens = null, int? RepairAttempts = null)
{
    /// <summary>What this trial spent, as one value.</summary>
    public BenchmarkEffort Effort => new(InferenceCalls, ElapsedSeconds, PromptTokens, CompletionTokens,
        RepairAttempts);

    public BenchmarkRun Require(BenchmarkCohort cohort)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        _ = HexId.Require(RunId);
        _ = Sha256Hex.Parse(CohortSha256);
        _ = Sha256Hex.Parse(ModelDigest);
        _ = Sha256Hex.Parse(ArtifactSha256);
        if (Repeat < 1 || Repeat > cohort.Repeats || Order < 1 || InferenceCalls < 0 || ElapsedSeconds < 0 ||
            PromptTokens is < 0 || CompletionTokens is < 0 || RepairAttempts is < 0 ||
            !Enum.IsDefined(Arm) || !cohort.Require().Arms.Contains(Arm) ||
            CohortSha256 != cohort.Digest() || Revision != cohort.Revision ||
            (Terminal is { } terminal && !Enum.IsDefined(terminal)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = cohort.Case(CaseId);
        return this;
    }
}

/// <summary>
/// One trusted criterion result, written by the Host from an independently admitted verification job.
/// Nothing a model says reaches this record: the scorer checks the bindings, and a field that merely
/// looks well formed is not evidence. The receipt is what ties it back to that admitted job.
/// </summary>
public sealed record BenchmarkEvidence(string CaseId, string CriterionId, string CohortSha256, int Revision,
    string ArtifactSha256, string ProjectId, string EvaluatorId, string EvaluatorVersionSha256,
    BenchmarkTier Tier, bool EvaluatorQualified, string ReceiptId, BenchmarkOutcome Outcome,
    DateTimeOffset RecordedUtc);
