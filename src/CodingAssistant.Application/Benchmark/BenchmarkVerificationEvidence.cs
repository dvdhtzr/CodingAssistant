using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Benchmark;

/// <summary>
/// One admitted verification job, as the Host read its receipt: what it was about, which independent
/// checks it observed, and whether the container it ran in was contained and cleaned up.
///
/// Every field here comes from a receipt. Nothing a model said, and nothing a caller decided, has a
/// field in this record — <see cref="EvaluatorQualified"/> least of all, which is read from the runtime
/// profile and is false while the static-web profile is unqualified for this.
/// </summary>
public sealed record BenchmarkVerificationJob(string ReceiptId, string ProjectId, string ArtifactSha256,
    string EvaluatorVersionSha256, bool EvaluatorQualified, bool CleanupConfirmed, string Status,
    IReadOnlyDictionary<string, bool> Checks);

/// <summary>
/// Turns one admitted verification job into the criterion evidence it supports, and nothing else.
///
/// It writes a row only where a receipt actually observed that criterion's check, and it writes no row
/// at all where the job was about another artifact, or where the container was not contained or not
/// confirmed cleaned up. An absent row is not a gap this has to fill: <see cref="BenchmarkScoring"/>
/// already blocks a criterion with no evidence, and blocking is the honest answer. Emitting a
/// <see cref="BenchmarkOutcome.Blocked"/> row here would be this module asserting something about the
/// artifact when the point is that nothing was learned about it.
/// </summary>
public static class BenchmarkVerificationEvidence
{
    /// <summary>The three independent tests the static-web profile declares, by the names criteria use.</summary>
    public const string AssetIntegrity = "static-web-asset-integrity.1";
    public const string JavaScriptSyntax = "static-web-js-syntax.1";
    public const string Chromium = "chromium-static-web.1";

    /// <summary>The status a receipt carries when its guest never got as far as reading the artifact.</summary>
    public const string Blocked = "BLOCKED";

    /// <summary>Which check in a receipt each of them is, by the receipt's own name for it.</summary>
    private static readonly IReadOnlyDictionary<string, string> Observed =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AssetIntegrity] = "local_assets_linked",
            [JavaScriptSyntax] = "javascript_syntax",
            [Chromium] = "browser_rendered",
        };

    /// <summary>
    /// What has to have held for any of it to be about the artifact. A guest that reached the network,
    /// wrote outside itself, ran as root or mounted the host did not observe this artifact under the
    /// protocol; it observed something else, and its checks are set aside rather than down-weighted.
    /// </summary>
    private static readonly string[] Containment =
    [
        "nonroot_seccomp_no_caps", "no_host_mounts_or_socket", "credentials_denied",
        "system_write_denied", "symlink_write_denied", "traversal_write_denied",
        "outbound_and_host_service_denied", "child_network_denied", "child_system_write_denied",
        "git_remote_denied",
    ];

    /// <summary>
    /// The rows this job supports for this trial. The outcome of each is the check's own result; the
    /// tier and the evaluator's identity come from the cohort and the receipt, never from a caller.
    /// </summary>
    public static IReadOnlyList<BenchmarkEvidence> Rows(BenchmarkCohort cohort, BenchmarkRun run,
        BenchmarkVerificationJob? job, DateTimeOffset recordedUtc)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        ArgumentNullException.ThrowIfNull(run);
        if (!Admitted(job, run))
        {
            return [];
        }

        var subject = cohort.Require().Case(run.CaseId);
        var rows = new List<BenchmarkEvidence>();
        foreach (var criterion in subject.Criteria.OrderBy(entry => entry.CriterionId, StringComparer.Ordinal))
        {
            // A criterion this job did not observe gets no row. That is not the same as a failed check,
            // and the two must never collapse into each other.
            if (criterion.VerifierId is not { } verifier || !Observed.TryGetValue(verifier, out var check) ||
                !job!.Checks.TryGetValue(check, out var passed))
            {
                continue;
            }

            rows.Add(new BenchmarkEvidence(run.CaseId, criterion.CriterionId, run.CohortSha256, run.Revision,
                run.ArtifactSha256, run.ProjectId, verifier, job.EvaluatorVersionSha256, criterion.Tier,
                job.EvaluatorQualified, job.ReceiptId,
                passed ? BenchmarkOutcome.Pass : BenchmarkOutcome.Fail, recordedUtc));
        }

        return rows;
    }

    /// <summary>
    /// Whether this job is evidence about this trial at all. Each of these is a binding, not a
    /// judgement: a job that fails one is not weaker evidence about this artifact, it is evidence about
    /// something else.
    /// </summary>
    private static bool Admitted(BenchmarkVerificationJob? job, BenchmarkRun run)
    {
        if (job is null || !HexId.IsValid(job.ReceiptId) || !Sha256Hex.IsValid(job.EvaluatorVersionSha256))
        {
            return false;
        }

        // The receipt has to be about this project's artifact, as this trial produced it.
        if (!string.Equals(job.ProjectId, run.ProjectId, StringComparison.Ordinal) ||
            !string.Equals(job.ArtifactSha256, run.ArtifactSha256, StringComparison.Ordinal))
        {
            return false;
        }

        // A guest that was not contained, or was not confirmed removed, observed nothing admissible.
        if (!job.CleanupConfirmed ||
            !Containment.All(name => job.Checks.TryGetValue(name, out var held) && held))
        {
            return false;
        }

        // A receipt whose own status says it was blocked is not a reading of the artifact.
        return !string.Equals(job.Status, Blocked, StringComparison.Ordinal);
    }
}
