using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>
/// The owner's act: read pages of one pinned profile, hold what was read, and let the owner approve or
/// discard each passage. Nothing here is reachable from an assignment, a plan, a run or an agent, and
/// nothing it stages is knowledge until the owner approves it in their own words.
/// </summary>
public sealed class DocumentationCurationService(IDocumentationFetcher fetcher, IDocumentationStagingStore staging,
    IKnowledgeSourceStore sources, ProjectService projects, TimeProvider clock)
{
    /// <summary>How many passages one project may hold unapproved. A read that would pass it is refused.</summary>
    public const int MaximumStaged = 64;

    public async Task<DocumentationReadResult> ReadAsync(ProjectId projectId, string profileId, string version,
        IReadOnlyList<string> urls, CancellationToken cancellation)
    {
        _ = await projects.GetAsync(projectId, cancellation);
        var profile = DocumentationSourceRegistry.Find(profileId);
        var held = await staging.ListAsync(projectId, cancellation);
        if (held.Count >= MaximumStaged)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        // The only call in the program that reaches a documentation host. It refuses unless the owner
        // has enabled fetching, and it is given addresses, never asked to find any.
        var pages = await fetcher.FetchAsync(profile, version, urls, cancellation);
        var now = clock.GetUtcNow();

        // Read and split once, before anything is written, so a page this reader refuses stops the act
        // before the owner is told anything was staged.
        var passages = Passages(profile, version, pages, now);
        if (held.Count + passages.Count > MaximumStaged)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var read = ActivityEvent.Create(projectId, "DocumentationPagesRead", now, new ActivityDetails(
            Actor: ActivityActor.HumanOwner,
            ReferenceType: "DocumentationProfile",
            ReferenceId: profile.ProfileId,
            PayloadJson: Payload(profile, version, pages, passages, now)));

        // The rows are built from the read event, so each passage can cite it as its evidence.
        var staged = await staging.StageAsync(projectId, read, (sequence, digest) =>
        [
            .. passages.Select(passage => StagedDocumentation.Stage(HexId.New(), projectId, profile,
                passage.Snapshot, passage.Excerpt, sequence, digest, now)),
        ], cancellation);

        return new DocumentationReadResult(profile.ProfileId, version, pages.Count, staged.Count,
            passages.Count - staged.Count, read.Sequence);
    }

    public async Task<StagedDocumentationList> ListAsync(ProjectId projectId, CancellationToken cancellation)
    {
        var now = clock.GetUtcNow();
        var held = await staging.ListAsync(projectId, cancellation);

        // The allowance is read with the list, so the owner sees what is left before they read a page
        // rather than after a refusal.
        var allowance = await sources.AllowanceAsync(projectId, KnowledgeOrigin.AuthoritativeDocumentation,
            cancellation);
        return new StagedDocumentationList(
        [
            .. held.Select(row =>
            {
                var snapshot = row.Snapshot(DocumentationSourceRegistry.Find(row.ProfileId), now);
                return new StagedDocumentationView(row.Id, row.ProfileId, row.CanonicalUrl, snapshot.DocumentVersion,
                    snapshot.Authority.ToString(), snapshot.HeadingPath, row.Title, row.Text, row.Ordinal,
                    Encoding.UTF8.GetByteCount(row.Text), row.ContentSha256, row.RetrievedUtc);
            }),
        ], held.Count, MaximumStaged, allowance);
    }

    public async Task<bool> DiscardAsync(ProjectId projectId, string id, CancellationToken cancellation)
    {
        var now = clock.GetUtcNow();
        var discarded = ActivityEvent.Create(projectId, "DocumentationStagingDiscarded", now, new ActivityDetails(
            Actor: ActivityActor.HumanOwner,
            ReferenceType: "DocumentationStaging",
            ReferenceId: id));
        return await staging.DiscardAsync(projectId, id, discarded, cancellation);
    }

    /// <summary>What approving this passage would mean, including the phrase the owner must then give.</summary>
    public async Task<KnowledgeSourcePreview> PreviewAsync(ProjectId projectId, string id,
        IReadOnlyList<KnowledgePurpose> purposes, string model, string modelDigest, CancellationToken cancellation) =>
        KnowledgeSourceApproval.Preview(await DraftAsync(projectId, id, purposes, model, modelDigest, cancellation));

    /// <summary>
    /// Approves one staged passage through the path every other source takes. The provenance is built
    /// here from the snapshot the owner was shown; a caller cannot supply one.
    /// </summary>
    public async Task<KnowledgeSourceSummary> ApproveAsync(ProjectId projectId, string id,
        IReadOnlyList<KnowledgePurpose> purposes, string model, string modelDigest, string? confirmation,
        CancellationToken cancellation) =>
        await sources.ApproveAsync(await DraftAsync(projectId, id, purposes, model, modelDigest, cancellation),
            confirmation, cancellation);

    private async Task<KnowledgeSourceDraft> DraftAsync(ProjectId projectId, string id,
        IReadOnlyList<KnowledgePurpose> purposes, string model, string modelDigest, CancellationToken cancellation)
    {
        var row = await staging.FindAsync(projectId, id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        return DocumentationApproval.Draft(row, DocumentationSourceRegistry.Find(row.ProfileId), purposes, model,
            modelDigest, clock.GetUtcNow());
    }

    /// <summary>Which profile, which version and which addresses were read. No page text.</summary>
    private static string Payload(DocumentationProfile profile, string version,
        IReadOnlyList<DocumentationFetch> pages,
        IReadOnlyList<(DocumentationSnapshot Snapshot, DocumentationExcerpt Excerpt)> passages,
        DateTimeOffset now) =>
        JsonSerializer.Serialize(new
        {
            profile = profile.ProfileId,
            profileVersion = profile.ProfileVersion,
            profileDigest = profile.Digest(),
            registryDigest = DocumentationSourceRegistry.Digest(),
            language = profile.Language.ToString(),
            framework = profile.Framework?.ToString(),
            frameworkVersion = profile.FrameworkVersion,
            authority = profile.Authority.ToString(),
            provenance = "PinnedOfficialProfile",
            cacheStatus = DocumentationCacheStatus.Fetched.ToString(),
            snapshotCount = passages.Count,
            snapshotSha256 = passages.Count == 1 ? passages[0].Snapshot.Digest(profile, now) : null,
            version,
            addresses = pages.Select(page => page.CanonicalUrl).ToArray(),
        });

    /// <summary>Every page read into passages, each with the snapshot that describes it.</summary>
    private static IReadOnlyList<(DocumentationSnapshot Snapshot, DocumentationExcerpt Excerpt)> Passages(
        DocumentationProfile profile, string version, IReadOnlyList<DocumentationFetch> pages, DateTimeOffset now)
    {
        var passages = new List<(DocumentationSnapshot, DocumentationExcerpt)>();
        foreach (var page in pages)
        {
            var excerpts = DocumentationPage.Excerpts(page.Html);

            // The version the document is recorded as is the one in its own address, which the host
            // controls. A version a page states in its text cannot change what the snapshot says.
            var documentVersion = profile.FrameworkVersion ?? version;
            var snapshots = DocumentationPage.Snapshots(profile, version, page.CanonicalUrl, documentVersion, excerpts,
                page.RetrievedUtc, DocumentationCacheStatus.Fetched, now);
            passages.AddRange(excerpts.Select((excerpt, index) => (snapshots[index], excerpt)));
        }

        return passages;
    }
}
