using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>
/// Scores host-provided retrieval observations against the embedded frozen corpus and persists one
/// complete report. This service performs no inference, network access, source acquisition or execution.
/// </summary>
public sealed class KnowledgeEvaluationService(IKnowledgeEvaluationStore reports)
{
    public async Task<KnowledgeEvaluationReport> EvaluateFrozenLanguageExpertAsync(
        IReadOnlyList<KnowledgeEvaluationObservation> observations, string reportId, DateTimeOffset recordedAt,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(observations);
        _ = HexId.Require(reportId);
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();
        if (observations.Count != corpus.Cases.Count || observations.Any(observation => observation is null) ||
            observations.Select(observation => observation.CaseId).Distinct(StringComparer.Ordinal).Count() != observations.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var scores = corpus.Cases.Select(subject =>
        {
            var observation = observations.SingleOrDefault(candidate => candidate.CaseId == subject.CaseId)
                ?? throw new DomainException(ErrorCode.InvalidInput);
            if (observation.Hits is null || observation.Hits.Count > KnowledgeRanking.MaximumResults)
                throw new DomainException(ErrorCode.InvalidInput);
            return KnowledgeEvaluationScoring.Score(subject, observation.Hits);
        }).ToArray();
        return await reports.SaveAsync(KnowledgeEvaluationReport.Compose(corpus, scores, reportId, recordedAt), cancellation);
    }
}
