using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Future V8 persistence boundary. Read the exact independent review and trusted binder preview
/// using this context's existing transaction. No production implementation is registered.</summary>
public interface INativeEvaluationEvidenceReader
{
    Task<NativeEvaluationEvidence?> ReadAsync(AppDbContext context, ProjectId projectId, string runId,
        string behavioralReviewId, CancellationToken cancellation);
}
