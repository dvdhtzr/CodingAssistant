using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class KnowledgeCurationPersistenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private IKnowledgeSourceStore Sources => db.Get<IKnowledgeSourceStore>();

    private async Task<KnowledgeSourceDraft> SeedAsync()
    {
        var project = Project.Create(HexId.New(), "Curated knowledge", "objective", DateTimeOffset.UtcNow);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.Projects.Add(project);
        await context.SaveChangesAsync(Token);
        return new(project.Id, HexId.New(), 0, null, "Reference", "Inert historical note",
            "nomic-embed-text:v1.5", Sha256Hex.Of("model").Value);
    }

    private Task<KnowledgeSourceSummary> ApproveAsync(KnowledgeSourceDraft draft) =>
        Sources.ApproveAsync(draft, KnowledgeSourceApproval.Preview(draft).Confirmation, Token);

    private async Task<ActivityEvent> EvidenceAsync(ProjectId project, string revision, ActivityActor actor, string kind,
        ActivityOrigin origin = ActivityOrigin.HostObservation)
    {
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        var row = ActivityEvent.Create(project, kind, DateTimeOffset.UtcNow,
            new ActivityDetails(actor, ReferenceType: "FixtureReview", ReferenceId: HexId.New(), SourceSha256: revision, Origin: origin));
        context.ActivityEvents.Add(row);
        await context.SaveChangesAsync(Token);
        return await context.ActivityEvents.AsNoTracking().SingleAsync(e => e.Sequence == row.Sequence, Token);
    }

    private static KnowledgeProvenance Learning(string revision, params ActivityEvent[] rows)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return new(KnowledgeOrigin.InstitutionalLearning, KnowledgeClaim.Observation, "Local review history",
            revision, "Project-private", today, today.AddDays(30), "Static review only; not runtime verification.",
            [KnowledgePurpose.Planning], rows.OrderBy(e => e.Sequence)
                .Select(e => new KnowledgeEvidencePointer(e.Sequence, KnowledgeCuration.EvidenceDigest(e))).ToArray());
    }

    [Fact]
    public async Task Institutional_learning_requires_same_project_same_revision_independent_durable_evidence()
    {
        var draft = await SeedAsync();
        var other = await SeedAsync();
        var revision = Sha256Hex.Of("source revision").Value;
        var review = await EvidenceAsync(draft.ProjectId, revision, ActivityActor.LeadSoftwareEngineer, "LeadReviewCompleted");
        var foreign = await EvidenceAsync(other.ProjectId, revision, ActivityActor.LeadSoftwareEngineer, "LeadReviewCompleted");
        var proposed = await EvidenceAsync(draft.ProjectId, revision, ActivityActor.LeadSoftwareEngineer,
            "LeadReviewCompleted", ActivityOrigin.AgentProposal);
        var wrong = await EvidenceAsync(draft.ProjectId, Sha256Hex.Of("another revision").Value,
            ActivityActor.LeadSoftwareEngineer, "LeadReviewCompleted");
        await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(draft with { Provenance = Learning(revision, foreign) }));
        await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(draft with { Provenance = Learning(revision, proposed) }));
        await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(draft with { Provenance = Learning(revision, wrong) }));
        var good = Learning(revision, review);
        await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(draft with
        {
            Provenance = good with { Evidence = [new(review.Sequence, Sha256Hex.Of("forged").Value)] },
        }));
        await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(draft with
        {
            Provenance = good with { Claim = KnowledgeClaim.AcceptedDecision },
        }));
        var approved = await ApproveAsync(draft with { Provenance = good });
        Assert.Equal(KnowledgeCuration.Serialize(good), approved.ProvenanceJson);
        var saved = await Sources.RequireCurrentAsync(draft.ProjectId, draft.SourceId, approved.Version, approved.ApprovalSha256, Token);
        Assert.Equal(approved.ProvenanceJson, saved.ProvenanceJson);
        Assert.Empty(await Sources.ListAsync(other.ProjectId, Token));
        await Sources.RevokeAsync(draft.ProjectId, draft.SourceId, approved.Version, approved.ApprovalSha256,
            KnowledgeSourceApproval.RevocationConfirmation(draft.ProjectId, draft.SourceId, approved.Version, approved.ApprovalSha256), Token);
        await Assert.ThrowsAsync<DomainException>(() => Sources.RequireCurrentAsync(draft.ProjectId, draft.SourceId,
            approved.Version, approved.ApprovalSha256, Token));
    }
    private static KnowledgeProvenance Documentation(string url, ActivityEvent read)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return new(KnowledgeOrigin.AuthoritativeDocumentation, KnowledgeClaim.Reference, url,
            "3.13 @ " + Sha256Hex.Of(url).Value[..16], "PSF-2.0", today, today.AddDays(180),
            "Reference material for one version only.", [KnowledgePurpose.Implementation],
            [new(read.Sequence, KnowledgeCuration.EvidenceDigest(read))], Sha256Hex.Of(url + " snapshot").Value);
    }

    [Fact]
    public async Task Documentation_sources_are_counted_apart_from_the_sources_the_owner_wrote()
    {
        var seed = await SeedAsync();
        var project = seed.ProjectId;
        var read = await EvidenceAsync(project, Sha256Hex.Of("read").Value, ActivityActor.HumanOwner,
            "DocumentationPagesRead");

        // Fill the allowance for sources the owner writes by hand, exactly as before this split.
        for (var i = 0; i < EfKnowledgeSourceStore.MaximumAuthorizedSources; i++)
        {
            _ = await ApproveAsync(seed with { SourceId = HexId.New(), Title = "Note " + i });
        }

        var full = await Assert.ThrowsAsync<DomainException>(() =>
            ApproveAsync(seed with { SourceId = HexId.New(), Title = "One too many" }));
        Assert.Equal(ErrorCode.ProjectSizeLimit, full.Error);

        // Documentation draws on its own allowance, so a full project still admits a read page's passages.
        var documentation = new List<KnowledgeSourceSummary>();
        for (var i = 0; i < 20; i++)
        {
            documentation.Add(await ApproveAsync(seed with
            {
                SourceId = HexId.New(),
                Title = "Passage " + i,
                Text = "Passage " + i + " of a documentation page.",
                Provenance = Documentation("https://docs.python.org/3.13/library/csv.html", read),
            }));
        }

        Assert.Equal(20, documentation.Count);

        var theirs = await Sources.AllowanceAsync(project, KnowledgeOrigin.InstitutionalLearning, Token);
        Assert.Equal(new KnowledgeSourceAllowance("InstitutionalLearning", 16,
            EfKnowledgeSourceStore.MaximumAuthorizedSources, 16, EfKnowledgeSourceStore.MaximumVersionsPerProject),
            theirs);

        var pages = await Sources.AllowanceAsync(project, KnowledgeOrigin.AuthoritativeDocumentation, Token);
        Assert.Equal(new KnowledgeSourceAllowance("AuthoritativeDocumentation", 20,
            EfKnowledgeSourceStore.MaximumAuthorizedDocumentationSources, 20,
            EfKnowledgeSourceStore.MaximumDocumentationVersionsPerProject), pages);

        // Revoking a passage returns its place in the documentation allowance and nothing else.
        var one = documentation[0];
        await Sources.RevokeAsync(project, one.SourceId, one.Version, one.ApprovalSha256,
            KnowledgeSourceApproval.RevocationConfirmation(project, one.SourceId, one.Version, one.ApprovalSha256),
            Token);
        Assert.Equal(19, (await Sources.AllowanceAsync(project, KnowledgeOrigin.AuthoritativeDocumentation, Token))
            .Authorized);
        Assert.Equal(16, (await Sources.AllowanceAsync(project, KnowledgeOrigin.ProjectReference, Token)).Authorized);

        // A passage may only name the owner's own documentation read. Any other host observation, and
        // any event of another project, is refused before a row is written.
        var other = await EvidenceAsync(project, Sha256Hex.Of("read").Value, ActivityActor.LeadSoftwareEngineer,
            "LeadReviewCompleted");
        await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(seed with
        {
            SourceId = HexId.New(),
            Title = "Cited the wrong event",
            Text = "A passage that names a review instead of a read.",
            Provenance = Documentation("https://docs.python.org/3.13/library/csv.html", other),
        }));
    }
}
