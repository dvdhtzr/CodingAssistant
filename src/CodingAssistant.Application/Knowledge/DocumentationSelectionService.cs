using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>
/// Which approved documentation an assignment is grounded in. This is retrieval's selection step and
/// nothing else: it reads what the owner has already approved, decides by rule which of it describes
/// the language version in hand, and records that decision. It fetches nothing, approves nothing,
/// embeds nothing and gives no agent a capability. A project with no documentation for the purpose
/// proceeds, and the record says that it did.
/// </summary>
public sealed class DocumentationSelectionService(IKnowledgeSourceStore sources, IActivityWriter activity,
    ProjectService projects, TimeProvider clock)
{
    /// <summary>The most this will put behind one purpose, whatever a caller asks for.</summary>
    public const int MaximumSelected = 8;

    /// <summary>A source that is documentation but cannot be retrieved yet.</summary>
    public const string NotPublished = "not-indexed";

    /// <summary>A source whose own provenance cannot be read back as a documentation reference.</summary>
    public const string Unreadable = "unreadable-reference";

    /// <summary>
    /// Selects, records and returns. The record is written whether or not anything was selected,
    /// because "this run had no documentation behind it" is the fact most worth keeping.
    /// </summary>
    public async Task<DocumentationSelectionView> SelectAsync(ProjectId projectId, DocumentationLanguage language,
        string version, KnowledgePurpose purpose, int limit, CancellationToken cancellation,
        DocumentationFramework? framework = null, string? frameworkVersion = null)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        if (!Enum.IsDefined(language) || !Enum.IsDefined(purpose) || limit is < 1 or > MaximumSelected)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var target = DocumentationVersion.Require(language, version);
        if ((framework is null) != (frameworkVersion is null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (framework is not null)
        {
            new ProjectFrameworkTarget(framework.Value, frameworkVersion!).Require();
        }

        var approved = await sources.ListAsync(projectId, cancellation);
        var candidates = new List<DocumentationCandidate>();
        var refused = new List<DocumentationSkip>();
        foreach (var source in approved.Where(source => source.Authorized))
        {
            if (Describe(source, refused) is { } candidate)
            {
                candidates.Add(candidate);
            }
        }

        var result = DocumentationSelection.Select(language, target, purpose, candidates, limit, framework,
            frameworkVersion);
        var skipped = result.Skipped.Concat(refused).OrderBy(skip => skip.SourceId, StringComparer.Ordinal).ToArray();
        var now = clock.GetUtcNow();
        var recorded = ActivityEvent.Create(projectId, "DocumentationSelectionRecorded", now, new ActivityDetails(
            Actor: ActivityActor.Host,
            ReferenceType: "DocumentationSelection",
            ReferenceId: purpose.ToString(),
            PayloadJson: Payload(result, skipped, framework, frameworkVersion)));
        await activity.AppendAsync(recorded, cancellation);
        return new DocumentationSelectionView(language.ToString(), target, purpose.ToString(),
            [.. result.Chosen.Select(View)], skipped, result.Empty, result.NearestOnly, recorded.Sequence,
            framework?.ToString(), frameworkVersion);
    }

    /// <summary>
    /// One approved source as a candidate, or null when it is not documentation at all. A source that
    /// is documentation but unusable is recorded as skipped rather than passed over in silence.
    /// </summary>
    private static DocumentationCandidate? Describe(KnowledgeSourceSummary source, List<DocumentationSkip> refused)
    {
        if (source.ProvenanceJson is not { } json)
        {
            return null;
        }

        KnowledgeProvenance provenance;
        DocumentationReference reference;
        DocumentationProfile profile;
        try
        {
            // Reading the provenance is inside the guard on purpose. A stored record that no longer
            // satisfies the curation rules it was written under — because the owner has since narrowed
            // them — makes exactly this call throw, and one such row must not stop every other source
            // in the project from grounding anything. It is skipped, and the skip is recorded.
            provenance = KnowledgeCuration.Read(json);
            if (provenance.Origin != KnowledgeOrigin.AuthoritativeDocumentation)
            {
                return null;
            }

            if (source.IndexState != KnowledgeIndexState.Published.ToString())
            {
                refused.Add(new DocumentationSkip(source.SourceId, NotPublished));
                return null;
            }

            reference = DocumentationApproval.Reference(provenance);
            profile = DocumentationSourceRegistry.Find(reference.ProfileId);

            // The profile must still be the one that read it, and must still cover the address it
            // names. A profile edited since approval does not quietly re-describe an old passage.
            var pathVersion = profile.Framework is null ? reference.DocumentVersion : profile.MinimumVersion;
            if (profile.ProfileVersion != reference.ProfileVersion ||
                DocumentationPath.Canonical(profile, pathVersion, reference.Locator) !=
                reference.Locator)
            {
                refused.Add(new DocumentationSkip(source.SourceId, Unreadable));
                return null;
            }
        }
        catch (DomainException)
        {
            refused.Add(new DocumentationSkip(source.SourceId, Unreadable));
            return null;
        }

        return new DocumentationCandidate(source.SourceId, source.Version, source.ApprovalSha256, source.Title,
            reference, profile.Language, profile.Authority, profile.Stability, provenance.Purposes,
            profile.Framework, profile.FrameworkVersion);
    }

    private static DocumentationSelectionEntry View(DocumentationChoice choice)
    {
        var profile = DocumentationSourceRegistry.Find(choice.Candidate.Reference.ProfileId);
        return new(choice.Candidate.SourceId, choice.Candidate.Version, choice.Candidate.ApprovalSha256,
            choice.Candidate.Title, choice.Candidate.Reference.Locator, choice.Candidate.Reference.DocumentVersion,
            choice.Candidate.Authority.ToString(), choice.Candidate.Stability.ToString(), choice.ExactVersion,
            profile.ProfileId, profile.ProfileVersion, profile.Digest(), choice.Candidate.Reference.SnapshotSha256);
    }

    /// <summary>What was selected and what was not. No passage text, as everywhere in the activity log.</summary>
    private static string Payload(DocumentationSelectionResult result, IReadOnlyList<DocumentationSkip> skipped,
        DocumentationFramework? framework, string? frameworkVersion) =>
        JsonSerializer.Serialize(new
        {
            language = result.Language.ToString(),
            version = result.Version,
            purpose = result.Purpose.ToString(),
            framework = framework?.ToString(),
            frameworkVersion,
            authority = result.Chosen.Select(choice => choice.Candidate.Authority.ToString())
                .Distinct(StringComparer.Ordinal).SingleOrDefault(),
            provenance = result.Chosen.Count > 0 ? "ApprovedDocumentation" : null,
            snapshotCount = result.Chosen.Count,
            snapshotSha256 = result.Chosen.Count == 1
                ? result.Chosen[0].Candidate.Reference.SnapshotSha256
                : null,
            empty = result.Empty,
            nearestOnly = result.NearestOnly,
            chosen = result.Chosen.Select(choice => new
            {
                choice.Candidate.SourceId,
                choice.Candidate.Version,
                choice.Candidate.ApprovalSha256,
                choice.Candidate.Reference.SnapshotSha256,
                choice.Candidate.Reference.DocumentVersion,
                authority = choice.Candidate.Authority.ToString(),
                choice.ExactVersion,
            }),
            skipped = skipped.Select(skip => new { skip.SourceId, skip.Reason }),
        });
}
