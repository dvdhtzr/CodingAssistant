using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Agents.Drafts;

/// <summary>
/// v1's legacy draft generator and HTML preview prompts (<c>LocalProjectDraftModel</c>, <c>LocalHtmlPreviewGenerator</c>),
/// verbatim; tests pin their hashes. v1 called Ollama directly; v2 runs them through the agent pipeline.
/// </summary>
public static class DraftContracts
{
    public const string ManifestPolicy = """
        You are a software engineer selecting a SOURCE FILE MANIFEST
        from an explicitly approved specification. This is NOT the
        Technical Lead's implementation task breakdown.
        Choose between ONE and FIVE essential text source/project files
        for an initial working draft. Pick paths
        and technologies appropriate to the actual specification, NEVER
        use a hard-coded C# repair fixture or welcome-page template.
        If the input includes an OWNER-APPROVED ARCHITECTURE BINDING,
        its selected stack and design choices are mandatory planning
        constraints; they outrank unapproved technical assumptions
        elsewhere in the product specification. Do not substitute
        an unselected platform, framework, or architecture style.
        Return ONLY a JSON object with this exact shape:
        {"files":[{"path":"index.html","purpose":"Browser entry point"},{"path":"app.js","purpose":"Interactive application logic"}]}
        This is an EXAMPLE of the shape only: choose file paths that
        match the actual approved stack and architectural decisions.
        Use the keys "files", "path", "purpose" EXACTLY. Never use
        "tasks", "summary", "dependsOn" or a top-level JSON array.
        File purposes must contain 5 to 240 characters. Every path
        must be distinct case-insensitively.
        Paths must be relative, plain ASCII, no leading dot, no parent
        traversal; up to 4 directory components. Valid extensions:
        .cs .csproj .ts .tsx .js .jsx .css .html .json .md .txt
        .py .sln .yml .yaml. Do not include scripts, credentials,
        environment files, binaries or package installs.
        Choose a coherent minimal implementable slice instead of
        pretending that a complex full application fits five files.
        """;

    public const string FilePolicy = """
        You are implementing ONE project source file from an approved
        specification. Return ONLY the complete source text for the
        requested file. No surrounding explanation, no tool calls,
        no shell commands, no Markdown code fence, no placeholders,
        no TODO-only stubs and no invented verification claims. The
        generated output is an UNTRUSTED DRAFT that will not be
        executed or compiled by this workflow. If OWNER-APPROVED
        ARCHITECTURE BINDING appears in the input, strictly use the
        selected technical choices; do not silently choose your own.
        Keep it below 15000 characters and make it internally
        consistent with earlier files.
        """;

    public const string HtmlPolicy = "Return ONLY one complete, minimal, static index.html document, starting with <!DOCTYPE html>. Use inline CSS if useful. No JavaScript, network, remote resources, forms, images, iframes, links, SVG, embedded content or markdown. Make the user's requested visible text prominent. Keep the entire answer under 3500 characters.";

    /// <summary>The longest single message sent; longer inputs continue in further messages (transport limit 18,000).</summary>
    public const int MaxMessageCharacters = 17000;

    /// <summary>A file manifest (v1 <c>ParseFileManifest</c>): {"files":[{"path","purpose"}]}, 1-5 entries, else INVALID_PROJECT_PLAN.</summary>
    public static IReadOnlyList<PlannedProjectFile> ParseManifest(string? result)
    {
        if (string.IsNullOrWhiteSpace(result) || result.Length > 16000)
        {
            throw Invalid();
        }

        try
        {
            using var parsed = JsonDocument.Parse(result);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object ||
                !parsed.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            {
                throw Invalid();
            }

            var entries = new List<PlannedProjectFile>();
            foreach (var item in files.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("path", out var path) ||
                    !item.TryGetProperty("purpose", out var purpose) || path.ValueKind != JsonValueKind.String ||
                    purpose.ValueKind != JsonValueKind.String)
                {
                    throw Invalid();
                }

                entries.Add(new PlannedProjectFile(path.GetString() ?? "", purpose.GetString() ?? ""));
                if (entries.Count > DraftRules.MaxFiles)
                {
                    throw Invalid();
                }
            }

            return DraftRules.ValidatePlan(entries);
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    /// <summary>Splits a labelled text into messages no longer than <see cref="MaxMessageCharacters"/>.</summary>
    public static IEnumerable<AgentMessage> Labelled(string label, string text)
    {
        var first = label + "\n";
        if (first.Length + text.Length <= MaxMessageCharacters)
        {
            yield return new AgentMessage(AgentSpeaker.User, first + text);
            yield break;
        }

        // Size every part by the longer continuation label, so no message exceeds the limit.
        var continued = label + " (continued)\n";
        var room = MaxMessageCharacters - continued.Length;
        for (var offset = 0; offset < text.Length; offset += room)
        {
            var part = text.Substring(offset, Math.Min(room, text.Length - offset));
            yield return new AgentMessage(AgentSpeaker.User, (offset == 0 ? first : continued) + part);
        }
    }

    private static DomainException Invalid() => new(ErrorCode.InvalidProjectPlan);
}

/// <summary>
/// The draft generator: one manifest call and one call per file, each a single attempt (the job owns the one
/// manifest correction, as in v1). Output is validated source text; nothing is run.
/// </summary>
public sealed class ProjectDraftAgent(AgentPipeline pipeline) : IProjectDrafter
{
    public Task<IReadOnlyList<PlannedProjectFile>> PlanAsync(DraftModelRequest request, CancellationToken cancellation)
    {
        var contract = new AgentContract<IReadOnlyList<PlannedProjectFile>>("draft.manifest", 1,
            (text, _) => Task.FromResult<AgentVerdict<IReadOnlyList<PlannedProjectFile>>>(
                new AgentVerdict<IReadOnlyList<PlannedProjectFile>>.Accept(DraftContracts.ParseManifest(text))),
            (_, _) => Task.FromResult<string?>(null));
        return pipeline.RunAsync(contract, Call(request, AgentPurpose.DraftPlan, DraftContracts.ManifestPolicy,
            [.. DraftContracts.Labelled("PROJECT OBJECTIVE:", request.Objective),
             .. DraftContracts.Labelled("APPROVED SPECIFICATION:", request.SourceSpecification)]), cancellation,
            artifactObservation: request.ArtifactObservation);
    }

    public Task<string> WriteAsync(DraftModelRequest request, PlannedProjectFile file, IReadOnlyList<ProjectDraftFile> previous,
        CancellationToken cancellation)
    {
        var path = SourceRules.SafePath(file.Path);
        if (previous.Count >= DraftRules.MaxFiles)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var earlier = string.Join("\n", previous.Select(f => "FILE " + f.Path + " (first 900 chars):\n" + f.Content[..Math.Min(900, f.Content.Length)]));
        var contract = new AgentContract<string>("draft.file", 1,
            (text, _) => Task.FromResult<AgentVerdict<string>>(new AgentVerdict<string>.Accept(SourceRules.ValidateSource(path, text))),
            (_, _) => Task.FromResult<string?>(null));
        return pipeline.RunAsync(contract, Call(request with { ReferenceId = request.ReferenceId + ":" + path }, AgentPurpose.DraftFile,
            DraftContracts.FilePolicy,
            [.. DraftContracts.Labelled("PROJECT OBJECTIVE:", request.Objective),
             .. DraftContracts.Labelled("APPROVED SPECIFICATION:", request.SourceSpecification),
             .. DraftContracts.Labelled("FILE TO CREATE:", path + "\nPURPOSE:\n" + file.Purpose + "\n\nPREVIOUS FILE CONTEXT:\n" + earlier)]),
            cancellation, artifactObservation: request.ArtifactObservation);
    }

    private static AgentCall Call(DraftModelRequest request, AgentPurpose purpose, string policy, IReadOnlyList<AgentMessage> messages) =>
        new(request.ProjectId, AgentRole.SoftwareEngineer, purpose, request.Model, request.ReferenceId, null, policy, messages);
}

/// <summary>The static HTML preview: one attempt, validated by the v1 rules.</summary>
public sealed class HtmlPreviewAgent(AgentPipeline pipeline) : IHtmlPreviewer
{
    public Task<string> GenerateAsync(ProjectId projectId, string model, string objective, CancellationToken cancellation) =>
        GenerateCoreAsync(projectId, model, objective, null, cancellation);

    public Task<string> GenerateObservedAsync(ProjectId projectId, string model, string objective, OrdinaryArtifactObservation observation,
        CancellationToken cancellation) => GenerateCoreAsync(projectId, model, objective, observation, cancellation);

    private Task<string> GenerateCoreAsync(ProjectId projectId, string model, string objective, OrdinaryArtifactObservation? observation,
        CancellationToken cancellation)
    {
        if (!HtmlArtifact.Models.Contains(model) || objective.Length is < 1 or > 4000)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var contract = new AgentContract<string>("html.preview", 1,
            (text, _) => Task.FromResult<AgentVerdict<string>>(new AgentVerdict<string>.Accept(HtmlArtifact.Validate(text))),
            (_, _) => Task.FromResult<string?>(null));
        return pipeline.RunAsync(contract, new AgentCall(projectId, AgentRole.SoftwareEngineer, AgentPurpose.HtmlPreview, model,
            "html-preview", null, DraftContracts.HtmlPolicy, [new AgentMessage(AgentSpeaker.User, objective)]), cancellation,
            artifactObservation: observation);
    }
}
