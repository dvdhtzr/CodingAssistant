using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Planning;

/// <summary>One owner-approved choice, copied from the exact approved decision revision.</summary>
public sealed record ArchitectureChoice(
    string Topic,
    int Revision,
    string ProposalSha256,
    string SelectedOptionId,
    string Label,
    string Benefit,
    string Tradeoff,
    string? RuntimeProfileId);

public enum ArchitectureReadinessStatus
{
    /// <summary>Both topics are approved for the current approved specification.</summary>
    Ready,

    /// <summary>At least one decision exists, but a topic is missing, unreviewed, deferred or stale.</summary>
    Incomplete,

    /// <summary>No decision has been proposed yet (v1 <c>LEGACY_UNBOUND</c>).</summary>
    NoDecisions,

    /// <summary>The latest specification is not approved.</summary>
    SpecificationNotApproved,
}

/// <summary>
/// The planning-only snapshot of both owner-approved decisions for the exact approved specification
/// (v1 <c>DraftArchitecturePolicy</c>). Its hash binds plans and later work to those decisions.
/// It is never a runtime or execution authorization.
/// </summary>
public sealed record ArchitectureBinding(
    ArchitectureReadinessStatus Status,
    string? Sha256,
    IReadOnlyList<string> BlockingTopics,
    IReadOnlyList<ArchitectureChoice> ApprovedChoices)
{
    public const int SchemaVersion = 1;

    public bool Ready => Status == ArchitectureReadinessStatus.Ready;

    /// <summary>The approved stack is the pure HTML/CSS/JavaScript profile.</summary>
    public bool StaticWeb =>
        ApprovedChoices.FirstOrDefault(c => c.Topic == "technology-stack")?.RuntimeProfileId == "static-web";

    /// <summary>The approved style is static web and the stack names no runtime. Models sometimes put the profile only there.</summary>
    public bool StaticWebByStyle =>
        ApprovedChoices.FirstOrDefault(c => c.Topic == "architecture-style")?.RuntimeProfileId == "static-web" &&
        ApprovedChoices.FirstOrDefault(c => c.Topic == "technology-stack") is { RuntimeProfileId: null };

    /// <summary>
    /// A declared static-web stack must not silently become another language (v1
    /// <c>DraftArchitecturePolicy.ValidateSourcePath</c>). Bounded plan validation, not a build or browser test.
    /// </summary>
    public void ValidateSourcePath(string path)
    {
        if (StaticWeb && Path.GetExtension(path) is not (".html" or ".css" or ".js" or ".json" or ".md"))
        {
            throw new DomainException(ErrorCode.ArchitecturePlanConflict);
        }
    }

    /// <summary>A static-web project needs a root index.html and only static-web paths (v1 <c>ValidatePlannedFiles</c>).</summary>
    public void ValidatePlannedFiles(IReadOnlyList<string> paths)
    {
        if (!StaticWeb)
        {
            return;
        }

        if (!paths.Any(p => string.Equals(p, "index.html", StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainException(ErrorCode.ArchitecturePlanConflict);
        }

        foreach (var path in paths)
        {
            ValidateSourcePath(path);
        }
    }

    /// <summary>
    /// The approved choices as model instructions for draft generation (v1 <c>DraftArchitecturePolicy.AsModelInstructions</c>,
    /// verbatim). Planning only; never execution permission.
    /// </summary>
    public string AsModelInstructions()
    {
        var lines = new List<string>
        {
            "OWNER-APPROVED ARCHITECTURE BINDING (planning-only; not execution permission)",
            "Immutable architecture SHA-256: " + Sha256,
            "These exact selected technical choices override any unapproved",
            "technical assumption in the earlier product specification.",
            "Plan and write files consistent with BOTH approved choices.",
            "Do not replace them with your preferred stack/architecture.",
        };
        foreach (var choice in ApprovedChoices)
        {
            lines.Add(choice.Topic + ": " + choice.Label + " (option " + choice.SelectedOptionId + ")");
            lines.Add("Benefit: " + choice.Benefit);
            lines.Add("Tradeoff: " + choice.Tradeoff);
            lines.Add("Declared runtime profile: " + (choice.RuntimeProfileId ?? "none; not qualified"));
        }

        if (StaticWeb)
        {
            lines.Add("STATIC WEB SOURCE PLAN RULES (mandatory):");
            lines.Add("The plan MUST contain the root entry file index.html.");
            lines.Add("Every path MUST end in .html, .css, .js, .json or .md.");
            lines.Add("Do NOT plan .ts, .tsx, .jsx, .cs, .csproj or Python files.");
            lines.Add("For interactive functionality, use plain JavaScript (.js).");
            lines.Add("Use at most five safe relative files. No package installation.");
        }

        lines.Add("Output remains unverified source only; do not execute anything.");
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Re-plan instructions after a file manifest violates the approved architecture (v1
    /// <c>PlanningCorrectionInstructions</c>, verbatim). Not permission to change that approval.
    /// </summary>
    public string PlanningCorrectionInstructions() => StaticWeb
        ? """
            FILE PLAN CORRECTION REQUIRED:
            Your previous source-file list violated the immutable
            owner-approved Static Web architecture. Return a NEW file
            plan consistent with the original specification and BOTH
            approved decisions. Do NOT change or re-interpret them.
            Include root index.html (exact filename).
            Only .html, .css, .js, .json, .md files are permitted.
            No React, TypeScript, C#, .tsx, .ts, .jsx, .csproj, .py,
            package installs or build tooling. Use plain JavaScript for
            browser interactions. Return between 1 and 5 valid relative
            paths. Each file needs a meaningful purpose.
            This is a file PLAN only; do not produce source text.
            """
        : """
            FILE PLAN CORRECTION REQUIRED:
            The previous file list was incompatible with the owner-approved
            architecture. Plan again without changing the approved choices.
            Return only the bounded file plan in the required JSON shape.
            """;

    /// <summary>Resolves readiness from the latest specification and the latest revision of each topic.</summary>
    public static ArchitectureBinding Resolve(ProjectId projectId, Specification? specification,
        IReadOnlyList<ArchitectureDecision> latestDecisions)
    {
        if (specification is not { Status: SpecificationStatus.Approved })
        {
            return new(ArchitectureReadinessStatus.SpecificationNotApproved, null, ArchitectureDecision.Topics, []);
        }

        var blocking = new List<string>();
        var choices = new List<ArchitectureChoice>();
        foreach (var topic in ArchitectureDecision.Topics)
        {
            var decision = latestDecisions.SingleOrDefault(d => d.Topic == topic);
            if (decision is not { Status: ArchitectureDecisionStatus.Approved, SelectedOption: { } selected } ||
                decision.SpecificationVersion != specification.Version || decision.SpecificationSha256 != specification.Sha256)
            {
                blocking.Add(topic);
                continue;
            }

            choices.Add(new ArchitectureChoice(topic, decision.Revision, decision.ProposalSha256, selected.Id, selected.Label,
                selected.Benefit, selected.Tradeoff, selected.RuntimeProfileId));
        }

        if (blocking.Count != 0)
        {
            var status = latestDecisions.Count == 0 ? ArchitectureReadinessStatus.NoDecisions : ArchitectureReadinessStatus.Incomplete;
            return new(status, null, blocking, []);
        }

        var hash = CanonicalJson.Hash(new
        {
            schemaVersion = SchemaVersion,
            projectId = projectId.Value,
            specificationVersion = specification.Version,
            specificationSha256 = specification.Sha256,
            choices,
        });
        return new(ArchitectureReadinessStatus.Ready, hash.Value, [], choices);
    }
}
