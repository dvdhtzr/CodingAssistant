using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

public sealed record StaticWebScopeFile(string Path, string Sha256, int Utf8Bytes);

public sealed record StaticWebVerificationScopePreview(
    int SchemaVersion, string TaskId, string EngineeringRunId, int PlanRevision, string PlanSha256,
    int SpecificationVersion, string SpecificationSha256, string ArchitectureSha256, string Model,
    string? SourceFingerprint, string? ScopeSha256, string? LineageSha256, string? ReviewBindingSha256,
    string Status, bool ExecutionEnabled, string VerificationStatus, IReadOnlyList<string> Blockers,
    IReadOnlyList<StaticWebScopeFile> Files);

/// <summary>Read-only candidate, never authority to execute. Retains the legacy descriptor hash and separately binds provenance.</summary>
public static class StaticWebVerificationScope
{
    public const int SchemaVersion = 1;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".css", ".js", ".json",
    };

    /// <param name="source">The saved run with its approved plan.</param>
    /// <param name="eitherChoice">Also accept a project whose approved architecture style, and not its technology choice, is static web.</param>
    public static StaticWebVerificationScopePreview Preview(VerificationSource source, bool eitherChoice = false)
    {
        var state = source.State;
        var run = state.Run;
        var planning = state.Planning;
        var files = state.Sources;
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        var safeFiles = new List<StaticWebScopeFile>();
        string? fingerprint = null;
        string? scope = null;
        string? reviewBinding = null;
        if (run.Status != EngineeringRunStatus.Generated)
        {
            problems.Add("SOURCE_NOT_COMPLETE");
        }

        if (!source.LatestSource)
        {
            problems.Add("SOURCE_NOT_LATEST");
        }

        var plan = planning.LatestPlan;
        if (plan is not { Status: ImplementationPlanStatus.Approved } || !planning.IsCurrent(plan) ||
            plan.ProjectId != run.ProjectId || plan.Revision != run.PlanRevision || plan.PlanSha256 != run.PlanSha256)
        {
            problems.Add("APPROVED_PLAN_MISMATCH");
        }

        if (planning.Specification is not { Status: SpecificationStatus.Approved } spec ||
            spec.Version != run.SpecificationVersion || spec.Sha256 != run.SpecificationSha256)
        {
            problems.Add("APPROVED_SPECIFICATION_MISMATCH");
        }

        var architecture = planning.Architecture;
        if (!architecture.Ready || architecture.Sha256 != run.ArchitectureSha256)
        {
            problems.Add("APPROVED_ARCHITECTURE_MISMATCH");
        }

        if (!architecture.StaticWeb && !(eitherChoice && architecture.StaticWebByStyle))
        {
            problems.Add("NOT_STATIC_WEB_PROFILE");
        }

        // Plan.Model identifies the Technical Lead, not the Software Engineer.
        // The exact SE model is bound by saved source provenance and the scope digest.
        if (!Domain.Inference.ModelName.IsValidLocal(run.Model))
        {
            problems.Add("MODEL_BINDING_CHANGED");
        }

        if (!Sha256Hex.IsValid(source.LineageSha256))
        {
            problems.Add("SOURCE_LINEAGE_INCOMPLETE");
        }

        if (files.Count is < 1 or > EngineeringLimits.MaxDistinctFiles)
        {
            problems.Add("SOURCE_FILE_COUNT_OUT_OF_BOUNDS");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var file in files.Take(EngineeringLimits.MaxDistinctFiles + 1))
        {
            if (!SourceRules.IsSafePath(file.Path) || !seen.Add(file.Path))
            {
                problems.Add("UNSAFE_OR_DUPLICATE_FILE_PATH");
                continue;
            }

            if (!AllowedExtensions.Contains(Path.GetExtension(file.Path)))
            {
                problems.Add("SOURCE_EXTENSION_OUT_OF_PROFILE");
                continue;
            }

            var length = Encoding.UTF8.GetByteCount(file.Content);
            totalBytes += length;
            if (length is < 1 or > 65536 || file.Content.Contains('\0'))
            {
                problems.Add("SOURCE_FILE_BOUNDS_INVALID");
                continue;
            }

            var computed = Sha256Hex.Of(file.Content).Value;
            if (file.Sha256 != computed)
            {
                problems.Add("SOURCE_FILE_HASH_MISMATCH");
                continue;
            }

            safeFiles.Add(new StaticWebScopeFile(file.Path, computed, length));
        }

        if (totalBytes > 160000 || files.Sum(f => (long)f.Content.Length) > EngineeringLimits.MaxTotalCharacters)
        {
            problems.Add("SOURCE_TOTAL_BOUNDS_INVALID");
        }

        if (!seen.Contains("index.html"))
        {
            problems.Add("MISSING_ROOT_INDEX_HTML");
        }

        if (problems.Count == 0)
        {
            var preflight = StaticWebSourcePreflight.Inspect(new SourceSnapshot(new SourceSnapshotRun(run.Id, run.Status.ToString()), files));
            if (preflight.Findings.Count > 0 || preflight.Status != "NO_ISSUES_DETECTED")
            {
                problems.Add("STATIC_SOURCE_PREFLIGHT_HAS_FINDINGS");
            }
        }

        var ordered = safeFiles.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        if (problems.Count == 0)
        {
            fingerprint = SourceFingerprints.Of(files);
            // Preserve the v1 descriptor's serialized property order and PascalCase file records.
            scope = Sha256Hex.Of(JsonSerializer.Serialize(new
            {
                schemaVersion = SchemaVersion,
                taskId = run.ProjectId.Value,
                runId = run.Id,
                run.PlanRevision,
                run.PlanSha256,
                run.SpecificationVersion,
                run.SpecificationSha256,
                run.ArchitectureSha256,
                run.Model,
                sourceFingerprint = fingerprint,
                files = ordered,
            })).Value;
            reviewBinding = CanonicalJson.Hash(new { schemaVersion = 1, scopeSha256 = scope, lineageSha256 = source.LineageSha256 }).Value;
        }

        return new StaticWebVerificationScopePreview(SchemaVersion, run.ProjectId.Value, run.Id, run.PlanRevision,
            run.PlanSha256, run.SpecificationVersion, run.SpecificationSha256, run.ArchitectureSha256, run.Model,
            fingerprint, scope, source.LineageSha256, reviewBinding, problems.Count == 0 ? "SCOPE_CANDIDATE" : "BLOCKED",
            false, "GENERATED_NOT_TESTED", problems.ToArray(), ordered);
    }
}
