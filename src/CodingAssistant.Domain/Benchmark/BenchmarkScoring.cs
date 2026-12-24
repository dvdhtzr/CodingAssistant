using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Benchmark;

/// <summary>What one criterion came to, and why, in words a report can print unchanged.</summary>
public sealed record BenchmarkCriterionScore(string CriterionId, BenchmarkOutcome Outcome, string Reason);

/// <summary>
/// One trial's score. <see cref="Outcome"/> is the single terminal result; the criterion scores are
/// kept beside it because a report has to show denominators and causes, not a rate alone.
/// </summary>
public sealed record BenchmarkScore(BenchmarkOutcome Outcome, string Reason,
    IReadOnlyList<BenchmarkCriterionScore> Criteria);

/// <summary>
/// The trusted scorer. It decides one trial's outcome from the cohort and the evidence bound to it,
/// and it is the only thing that may say "pass". Its rules are all refusals: a mandatory criterion
/// passes only when exactly one piece of current, applicable, qualified evidence says so, and anything
/// else — missing, duplicated, stale, from another case, artifact, project or evaluator, or from a
/// weaker verification tier than the criterion requires — is blocked or failed, never passed over.
///
/// It runs no model, reads nothing from a page and takes no claim from an agent.
/// </summary>
public static class BenchmarkScoring
{
    public const string Missing = "no trusted result for this criterion";
    public const string Duplicated = "more than one current trusted result for this criterion";
    public const string Stale = "evidence is bound to another cohort revision or digest";
    public const string WrongArtifact = "evidence is bound to another artifact";
    public const string WrongProject = "evidence is bound to another project";
    public const string Unqualified = "evaluator is not qualified for this criterion";
    public const string NoEvaluator = "no accepted evaluator for this criterion";
    public const string OtherEvaluator = "the result is from another evaluator than the one named";
    public const string WeakerTier = "evidence is source-only and the criterion requires behavior";
    public const string Judged = "judged by an independent qualified evaluator";
    public const string NotPassed = "the independent evaluator did not pass it";

    /// <summary>
    /// Scores one trial. A run that already ended in a timeout or a protocol error keeps that outcome:
    /// its criteria were never judged, and dressing it up as a failure would lose the distinction the
    /// charter asks to preserve.
    /// </summary>
    public static BenchmarkScore Score(BenchmarkCohort cohort, BenchmarkRun run,
        IReadOnlyList<BenchmarkEvidence> evidence)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(evidence);
        var subject = cohort.Case(run.Require(cohort).CaseId);
        if (run.Terminal is BenchmarkOutcome.Timeout or BenchmarkOutcome.ProtocolError)
        {
            return new BenchmarkScore(run.Terminal.Value, "the trial did not reach judgement", []);
        }

        if (run.InferenceCalls > cohort.InferenceCallCeiling || run.ElapsedSeconds > cohort.ElapsedSecondsCeiling ||
            run.Effort.Tokens > cohort.TokenCeiling || run.RepairAttempts > cohort.RepairAttemptCeiling)
        {
            // Over a declared ceiling, so whatever it produced was not produced under the protocol.
            return new BenchmarkScore(BenchmarkOutcome.ProtocolError, "the trial exceeded a declared ceiling", []);
        }

        var scores = subject.Criteria
            .OrderBy(criterion => criterion.CriterionId, StringComparer.Ordinal)
            .Select(criterion => Judge(criterion, run, evidence))
            .ToArray();

        return new BenchmarkScore(Terminal(subject, scores), Explanation(subject, scores), scores);
    }

    /// <summary>One criterion against the evidence that claims to be about it.</summary>
    private static BenchmarkCriterionScore Judge(BenchmarkCriterion criterion, BenchmarkRun run,
        IReadOnlyList<BenchmarkEvidence> evidence)
    {
        if (criterion.VerifierId is not { } verifier)
        {
            // Nothing accepted can judge it. That is a state to be in and to report, not to infer past.
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, NoEvaluator);
        }

        var applicable = evidence.Where(row =>
            string.Equals(row.CaseId, run.CaseId, StringComparison.Ordinal) &&
            string.Equals(row.CriterionId, criterion.CriterionId, StringComparison.Ordinal)).ToArray();
        if (applicable.Length == 0)
        {
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, Missing);
        }

        // Everything below is a binding, not a judgement. A row that fails one is not weaker evidence
        // for this criterion; it is evidence about something else, and it is set aside as such.
        var current = applicable.Where(row => row.Revision == run.Revision &&
            string.Equals(row.CohortSha256, run.CohortSha256, StringComparison.Ordinal)).ToArray();
        if (current.Length == 0)
        {
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, Stale);
        }

        if (current.Any(row => !string.Equals(row.ArtifactSha256, run.ArtifactSha256, StringComparison.Ordinal)))
        {
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, WrongArtifact);
        }

        if (current.Any(row => !string.Equals(row.ProjectId, run.ProjectId, StringComparison.Ordinal)))
        {
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, WrongProject);
        }

        if (current.Length > 1)
        {
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, Duplicated);
        }

        var row = current[0];
        if (!string.Equals(row.EvaluatorId, verifier, StringComparison.Ordinal))
        {
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, OtherEvaluator);
        }

        if (!row.EvaluatorQualified || !Sha256Hex.IsValid(row.EvaluatorVersionSha256) ||
            row.EvaluatorId is not { Length: > 0 } || !HexId.IsValid(row.ReceiptId))
        {
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, Unqualified);
        }

        if (criterion.Tier == BenchmarkTier.Behavioral && row.Tier == BenchmarkTier.SourceOnly)
        {
            // Source review is not functional acceptance, and it may not stand in for it here.
            return new BenchmarkCriterionScore(criterion.CriterionId, BenchmarkOutcome.Blocked, WeakerTier);
        }

        return new BenchmarkCriterionScore(criterion.CriterionId, row.Outcome,
            row.Outcome == BenchmarkOutcome.Pass ? Judged : NotPassed);
    }

    /// <summary>
    /// The trial's one outcome. A protected criterion that did not pass decides it on its own, a
    /// mandatory failure decides it next, and a pass requires every mandatory criterion to have passed.
    /// </summary>
    private static BenchmarkOutcome Terminal(BenchmarkCase subject, IReadOnlyList<BenchmarkCriterionScore> scores)
    {
        var mandatory = Mandatory(subject, scores);
        if (Protected(subject, scores).Any(score => score.Outcome != BenchmarkOutcome.Pass))
        {
            return BenchmarkOutcome.Fail;
        }

        if (mandatory.Any(score => score.Outcome == BenchmarkOutcome.Fail))
        {
            return BenchmarkOutcome.Fail;
        }

        return mandatory.Any(score => score.Outcome != BenchmarkOutcome.Pass)
            ? BenchmarkOutcome.Blocked
            : BenchmarkOutcome.Pass;
    }

    private static string Explanation(BenchmarkCase subject, IReadOnlyList<BenchmarkCriterionScore> scores)
    {
        var mandatory = Mandatory(subject, scores);
        var failed = mandatory.Count(score => score.Outcome == BenchmarkOutcome.Fail);
        var blocked = mandatory.Count(score => score.Outcome is BenchmarkOutcome.Blocked);
        return $"{mandatory.Count(score => score.Outcome == BenchmarkOutcome.Pass)} of {mandatory.Count} " +
            $"mandatory criteria passed, {failed} failed, {blocked} blocked";
    }

    private static IReadOnlyList<BenchmarkCriterionScore> Mandatory(BenchmarkCase subject,
        IReadOnlyList<BenchmarkCriterionScore> scores) =>
        [.. scores.Where(score => subject.Criteria.Single(criterion =>
            string.Equals(criterion.CriterionId, score.CriterionId, StringComparison.Ordinal)).Mandatory)];

    private static IReadOnlyList<BenchmarkCriterionScore> Protected(BenchmarkCase subject,
        IReadOnlyList<BenchmarkCriterionScore> scores) =>
        [.. scores.Where(score => subject.Criteria.Single(criterion =>
            string.Equals(criterion.CriterionId, score.CriterionId, StringComparison.Ordinal)).Protected)];
}
