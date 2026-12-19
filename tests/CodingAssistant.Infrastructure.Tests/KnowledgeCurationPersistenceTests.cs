using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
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
}
