using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfLeadReviewStore : IReviewKnowledgeStore
{
    public Task<LeadReviewBinding> PreviewAsync(ProjectId projectId, string runId, string sourceSha256,
        string model, string modelDigest, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var source = await CaptureAsync(context, projectId, HexId.Require(runId), cancellation);
            var binding = Binding(source, model, modelDigest);
            if (binding.SourceSha256 != sourceSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return binding;
        }, cancellation);

    public Task<LeadReviewRun> AdmitAsync(ProjectId projectId, LeadReviewBinding expected, AgentRole role,
        KnowledgeJobGrant grant, string? confirmation, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var source = await CaptureAsync(context, projectId, HexId.Require(expected.RunId), cancellation);
            var current = Binding(source, expected.Model, expected.ModelDigest);
            if (current != expected)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            grant.RequireBinding(projectId, role, current.Digest(role), current.Model, current.ModelDigest, confirmation);
            var review = await AddReviewAsync(context, projectId, current with { KnowledgeGrant = grant }, role,
                now, cancellation);
            var job = context.Jobs.Local.Single(j => j.Id == review.Id);
            await EfKnowledgeJobAdmission.AddAsync(context, job, review.RunId, grant, confirmation, now, cancellation);
            await context.SaveChangesAsync(cancellation);
            return review;
        }, cancellation);
}
