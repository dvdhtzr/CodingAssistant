using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Benchmark;

/// <summary>
/// The one figure a later experiment will be judged on. Two are offered because the charter offers
/// two; a third, chosen after a result is seen, is what this enumeration exists to prevent.
/// </summary>
public enum BenchmarkMetric
{
    /// <summary>Paired pass-rate difference, in percentage points.</summary>
    PairedPassRatePercentagePoints = 0,

    /// <summary>Relative reduction in failures, as a percentage of the baseline's failures.</summary>
    RelativeFailureReductionPercent = 1,
}

/// <summary>
/// A target locked before treatment: which cohort and plan it is about, which figure will decide it,
/// the threshold that figure must reach, and that the holdout was untouched when it was locked. It
/// carries the baseline report's digest, so a target cannot later be said to have been set against a
/// baseline that did not exist yet, or against a different one.
/// </summary>
public sealed record BenchmarkPreregistration(string PreregistrationId, string BaselineReportSha256,
    string CohortSha256, string PlanSha256, BenchmarkMetric Metric, int Threshold, bool HoldoutUntouched,
    DateTimeOffset LockedUtc)
{
    /// <summary>The charter's floors. A target below one of these is not the target it names.</summary>
    public const int MinimumPercentagePoints = 20;
    public const int MinimumRelativeReductionPercent = 30;

    public BenchmarkPreregistration Require()
    {
        _ = HexId.Require(PreregistrationId);
        _ = Sha256Hex.Parse(BaselineReportSha256);
        _ = Sha256Hex.Parse(CohortSha256);
        _ = Sha256Hex.Parse(PlanSha256);
        var floor = Metric switch
        {
            BenchmarkMetric.PairedPassRatePercentagePoints => MinimumPercentagePoints,
            BenchmarkMetric.RelativeFailureReductionPercent => MinimumRelativeReductionPercent,
            _ => throw new DomainException(ErrorCode.InvalidInput),
        };

        if (Threshold < floor || Threshold > 100 || !HoldoutUntouched ||
            LockedUtc == default || !Enum.IsDefined(Metric))
        {
            // A lock taken after the holdout was looked at locks nothing, and neither does one with no
            // moment attached to it.
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    /// <summary>
    /// The lock for this baseline, or a refusal. The target is set against the report it names and no
    /// other, and a second lock over the same cohort may not name a different figure or a lower
    /// threshold: that is switching metrics after the fact, which is the thing being prevented.
    /// </summary>
    public BenchmarkPreregistration Lock(BenchmarkReport baseline, BenchmarkPreregistration? existing)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        _ = Require();
        if (BaselineReportSha256 != baseline.Digest() ||
            CohortSha256 != baseline.Rollup.CohortSha256 || PlanSha256 != baseline.Rollup.PlanSha256)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (existing is not null &&
            (existing.CohortSha256 != CohortSha256 || existing.Metric != Metric ||
             existing.Threshold > Threshold || existing.LockedUtc > LockedUtc))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return this;
    }
}

/// <summary>What a marker came to, and every reason it has not been earned, in the order they read.</summary>
public sealed record BenchmarkMarkerState(string Marker, bool Earned, IReadOnlyList<string> Unmet);

/// <summary>
/// The rule for AEI-1's marker. It is a list of refusals and it is deliberately hard: a baseline that
/// is not on the pinned model, a pair that never completed, a run the readback refused, a criterion
/// nobody can judge, a figure some trial did not record, a result nobody reproduced, or a target that
/// was not locked against this very report each keep the marker unearned, and each is named.
/// </summary>
public static class BenchmarkMarker
{
    public const string Baseline = "AEI1_BENCHMARK_BASELINE_PASS";

    public const string NotActualModel = "the baseline is not from the pinned model on the owner's host";
    public const string IncompletePairs = "a pair never completed, so the comparison is over fewer trials";
    public const string Refused = "the readback refused a run, so the trials are not all accounted for";
    public const string Unjudgeable = "a criterion in the cohort has no accepted evaluator";
    public const string Unmeasured = "a required figure was not recorded for every trial";
    public const string NotReproduced = "no independent recomputation agrees with this report";
    public const string NotPreregistered = "no target was locked against this baseline";
    public const string NotPreflighted = "the trials were not run under a preflight that allowed them";
    public const string NoTrials = "no trial has been run";

    /// <summary>
    /// Whether the marker is earned, and what stands in the way. Nothing here infers a pass from the
    /// absence of a failure: every requirement is checked for, and an unmet one is stated.
    /// </summary>
    public static BenchmarkMarkerState Evaluate(BenchmarkCohort cohort, BenchmarkReport? report,
        BenchmarkReport? reproduction, BenchmarkPreregistration? preregistration,
        BenchmarkReadiness? readiness = null)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        var unmet = new List<string>();
        if (report is null)
        {
            unmet.Add(NoTrials);
        }
        else
        {
            if (report.Kind != BenchmarkEvidenceKind.ActualModel)
            {
                unmet.Add(NotActualModel);
            }

            if (report.Rollup.PairsComplete == 0)
            {
                unmet.Add(NoTrials);
            }

            if (report.Rollup.PairsIncomplete > 0)
            {
                unmet.Add(IncompletePairs);
            }

            if (report.Rollup.Refusals.Count > 0)
            {
                unmet.Add(Refused);
            }

            if (report.UnavailableFigures.Count > 0)
            {
                unmet.Add(Unmeasured);
            }

            if (reproduction is null || !report.Reproduces(reproduction))
            {
                unmet.Add(NotReproduced);
            }

            if (preregistration is null || preregistration.BaselineReportSha256 != report.Digest())
            {
                unmet.Add(NotPreregistered);
            }

            if (report.Kind == BenchmarkEvidenceKind.ActualModel && readiness is not { MayBegin: true })
            {
                // Trials on the model are the owner's to allow. A baseline from trials no preflight
                // allowed is a result nobody authorized, however clean the result looks.
                unmet.Add(NotPreflighted);
            }
        }

        if (cohort.Require().Cases.SelectMany(entry => entry.Criteria).Any(criterion => criterion.VerifierId is null))
        {
            unmet.Add(Unjudgeable);
        }

        return new BenchmarkMarkerState(Baseline, unmet.Count == 0, unmet);
    }
}
