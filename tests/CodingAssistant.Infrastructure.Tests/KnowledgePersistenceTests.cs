using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class KnowledgePersistenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private IKnowledgeSourceStore Sources => db.Get<IKnowledgeSourceStore>();
    private IKnowledgeIndexStore Indexes => db.Get<IKnowledgeIndexStore>();

    private async Task<KnowledgeSourceDraft> SeedAsync(string text = "Reference material for the architect.")
    {
        var project = Project.Create(HexId.New(), "Knowledge", "objective", DateTimeOffset.UtcNow);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.Projects.Add(project);
        await context.SaveChangesAsync(Token);
        return new(project.Id, HexId.New(), 0, null, "Project documentation", text,
            "nomic-embed-text:v1.5", Sha256Hex.Of("fixture-model").Value);
    }

    private Task<KnowledgeSourceSummary> ApproveAsync(KnowledgeSourceDraft draft) =>
        Sources.ApproveAsync(draft, KnowledgeSourceApproval.Preview(draft).Confirmation, Token);

    private async Task<KnowledgeIndexRequest> IndexRequestAsync(ProjectId project, KnowledgeSourceSummary summary)
    {
        var source = await Sources.RequireCurrentAsync(project, summary.SourceId, summary.Version, summary.ApprovalSha256, Token);
        var request = HexId.New();
        return new(project, summary.SourceId, summary.Version, summary.ApprovalSha256, request,
            KnowledgeIndexProtocol.Confirmation(source, request));
    }

    [Fact]
    public async Task Source_versions_are_isolated_immutable_idempotent_and_revocable()
    {
        var draft = await SeedAsync();
        var other = await SeedAsync();
        var first = await ApproveAsync(draft);
        Assert.Equal(first, await ApproveAsync(draft));
        Assert.Empty(await Sources.ListAsync(other.ProjectId, Token));
        await Assert.ThrowsAsync<DomainException>(() => Sources.RequireCurrentAsync(other.ProjectId, first.SourceId,
            first.Version, first.ApprovalSha256, Token));

        var next = draft with
        {
            ExpectedVersion = first.Version,
            PreviousApprovalSha256 = first.ApprovalSha256,
            Text = "Updated project reference.",
        };
        var second = await ApproveAsync(next);
        Assert.Equal(2, second.Version);
        await Assert.ThrowsAsync<DomainException>(() => Sources.RequireCurrentAsync(draft.ProjectId, first.SourceId,
            first.Version, first.ApprovalSha256, Token));
        Assert.Equal(second, Assert.Single(await Sources.ListAsync(draft.ProjectId, Token)));
        await Sources.RevokeAsync(draft.ProjectId, second.SourceId, second.Version, second.ApprovalSha256,
            KnowledgeSourceApproval.RevocationConfirmation(draft.ProjectId, second.SourceId, second.Version, second.ApprovalSha256), Token);
        Assert.False(Assert.Single(await Sources.ListAsync(draft.ProjectId, Token)).Authorized);
        await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(next));

        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        var rows = await context.KnowledgeSources.Where(s => s.ProjectId == draft.ProjectId)
            .OrderBy(s => s.Version).ToListAsync(Token);
        Assert.Equal(2, rows.Count);
        Assert.Equal(draft.Text, rows[0].Text);
        Assert.NotNull(rows[0].SupersededUtc);
        Assert.NotNull(rows[1].RevokedUtc);
    }

    [Fact]
    public async Task Index_publication_requires_complete_exact_accepted_leases_and_can_be_read_after_reopen()
    {
        var draft = await SeedAsync(new string('a', 1800));
        var summary = await ApproveAsync(draft);
        var request = await IndexRequestAsync(draft.ProjectId, summary);
        var source = await Indexes.BeginAsync(request, Token);
        await Assert.ThrowsAsync<DomainException>(() => Indexes.BeginAsync(request, Token));
        var chunks = KnowledgeChunker.Split(source.ProjectId, source.SourceId, source.Text);
        var entries = new List<KnowledgeIndexEntry>();

        // Model-free fixture: synthetic lease/activity, not actual Ollama evidence.
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            foreach (var chunk in chunks)
            {
                var chunkRequest = KnowledgeIndexProtocol.ChunkRequestId(source, chunk);
                var vector = new[] { 0.5f, 1f };
                var digest = KnowledgeIndexProtocol.VectorHash(vector);
                var lease = InferenceLease.Start(source.ProjectId, AgentRole.SolutionArchitect,
                    "knowledge:" + chunkRequest, chunk.TextSha256, source.Model, DateTimeOffset.UtcNow);
                lease.Observe(new ResponseObservation(source.ModelDigest, source.ModelDigest, digest));
                lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
                context.InferenceLeases.Add(lease);
                context.ActivityEvents.Add(ActivityEvent.Create(source.ProjectId, "OllamaResponseAccepted",
                    DateTimeOffset.UtcNow, new ActivityDetails(ActivityActor.SolutionArchitect, ReferenceType: "OllamaRequest",
                        ReferenceId: lease.Id, SourceSha256: chunk.TextSha256, Model: source.Model)));
                entries.Add(new(chunk.Offset, chunk.TextSha256, chunkRequest, lease.Id, digest, vector));
            }

            await context.SaveChangesAsync(Token);
        }

        await Assert.ThrowsAsync<DomainException>(() => Indexes.PublishAsync(request, [entries[0]], Token));
        var fake = entries[0] with { LeaseId = HexId.New() };
        await Assert.ThrowsAsync<DomainException>(() => Indexes.PublishAsync(request, [fake, entries[1]], Token));
        var stillIndexing = await Sources.RequireCurrentAsync(source.ProjectId, source.SourceId, source.Version,
            source.ApprovalSha256, Token);
        Assert.Null(stillIndexing.IndexJson);
        Assert.Equal(KnowledgeIndexState.Indexing, stillIndexing.IndexState);

        await Indexes.PublishAsync(request, entries, Token);
        var persisted = await Sources.RequireCurrentAsync(source.ProjectId, source.SourceId, source.Version,
            source.ApprovalSha256, Token);
        Assert.Equal(KnowledgeIndexState.Published, persisted.IndexState);
        Assert.Equal(entries.Select(e => e.VectorSha256), persisted.ReadIndex().Select(e => e.VectorSha256));
        await Assert.ThrowsAsync<DomainException>(() => Indexes.PublishAsync(request, entries, Token));
    }

    [Fact]
    public async Task Recovery_interrupts_incomplete_index_without_replaying_or_publishing()
    {
        var draft = await SeedAsync();
        var summary = await ApproveAsync(draft);
        var request = await IndexRequestAsync(draft.ProjectId, summary);
        _ = await Indexes.BeginAsync(request, Token);
        await Indexes.RecoverAsync(Token);
        var interrupted = await Sources.RequireCurrentAsync(draft.ProjectId, summary.SourceId, summary.Version,
            summary.ApprovalSha256, Token);
        Assert.Equal(KnowledgeIndexState.Interrupted, interrupted.IndexState);
        Assert.Null(interrupted.IndexJson);
        await Assert.ThrowsAsync<DomainException>(() => Indexes.BeginAsync(request, Token));
        await Assert.ThrowsAsync<DomainException>(() => Indexes.PublishAsync(request, [], Token));
    }

    [Fact]
    public async Task Revoked_and_failed_claims_cannot_publish_or_replay()
    {
        var draft = await SeedAsync();
        var summary = await ApproveAsync(draft);
        var request = await IndexRequestAsync(draft.ProjectId, summary);
        _ = await Indexes.BeginAsync(request, Token);
        await Sources.RevokeAsync(draft.ProjectId, summary.SourceId, summary.Version, summary.ApprovalSha256,
            KnowledgeSourceApproval.RevocationConfirmation(draft.ProjectId, summary.SourceId, summary.Version, summary.ApprovalSha256), Token);
        await Assert.ThrowsAsync<DomainException>(() => Indexes.RequireIndexingAsync(request, Token));
        await Assert.ThrowsAsync<DomainException>(() => Indexes.PublishAsync(request, [], Token));

        var otherDraft = await SeedAsync();
        var other = await ApproveAsync(otherDraft);
        var otherRequest = await IndexRequestAsync(otherDraft.ProjectId, other);
        _ = await Indexes.BeginAsync(otherRequest, Token);
        await Indexes.StopAsync(otherRequest, Token);
        await Assert.ThrowsAsync<DomainException>(() => Indexes.BeginAsync(otherRequest, Token));
        var stopped = await Sources.RequireCurrentAsync(otherDraft.ProjectId, other.SourceId, other.Version, other.ApprovalSha256, Token);
        Assert.Equal(KnowledgeIndexState.Failed, stopped.IndexState);
        Assert.Null(stopped.IndexJson);
    }
}
