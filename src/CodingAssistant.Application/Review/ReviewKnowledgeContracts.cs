using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

public sealed record KnowledgeReviewRequest(string RunId, string SourceSha256, KnowledgeJobSelection Knowledge);

public interface IReviewKnowledgeStore
{
    Task<LeadReviewBinding> PreviewAsync(ProjectId projectId, string runId, string sourceSha256,
        string model, string modelDigest, CancellationToken cancellation);

    Task<LeadReviewRun> AdmitAsync(ProjectId projectId, LeadReviewBinding expected, AgentRole role,
        KnowledgeJobGrant grant, string? confirmation, DateTimeOffset now, CancellationToken cancellation);
}
