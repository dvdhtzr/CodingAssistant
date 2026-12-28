using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Application.Tests;

public sealed class KnowledgeEvaluationServiceTests
{
    [Fact]
    public async Task Frozen_evaluation_scores_complete_host_observations_and_persists_one_report()
    {
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();
        var reports = new CapturingStore();
        var service = new KnowledgeEvaluationService(reports);
        var observations = corpus.Cases.Select(subject => new KnowledgeEvaluationObservation(subject.CaseId,
            subject.RelevantChunkKeys.Count == 0
                ? []
                : [new KnowledgeEvaluationHit(subject.RelevantChunkKeys[0], subject.Language, subject.Version,
                    subject.Authority, 100, subject.Framework, subject.FrameworkVersion)])).ToArray();

        var report = await service.EvaluateFrozenLanguageExpertAsync(observations, new string('a', 32),
            DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Same(report, reports.Saved);
        Assert.Equal(27, report.Scores.Count);
        Assert.All(report.Scores, score => Assert.Equal(1d, score.RecallAtK));
        Assert.Equal(1d, report.Scores.Single(score => score.CaseId == "react-hooks").FrameworkCorrectness);
    }

    [Fact]
    public async Task Frozen_evaluation_refuses_missing_or_unbounded_observations()
    {
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();
        var service = new KnowledgeEvaluationService(new CapturingStore());
        var observations = corpus.Cases.Select(subject => new KnowledgeEvaluationObservation(subject.CaseId,
            subject.RelevantChunkKeys.Count == 0
                ? []
                : [new KnowledgeEvaluationHit(subject.RelevantChunkKeys[0], subject.Language, subject.Version,
                    subject.Authority, 100, subject.Framework, subject.FrameworkVersion)])).ToList();
        observations.RemoveAt(0);

        await Assert.ThrowsAsync<DomainException>(() => service.EvaluateFrozenLanguageExpertAsync(observations,
            new string('b', 32), DateTimeOffset.UtcNow, CancellationToken.None));
    }

    private sealed class CapturingStore : IKnowledgeEvaluationStore
    {
        public KnowledgeEvaluationReport? Saved { get; private set; }

        public Task<KnowledgeEvaluationReport> SaveAsync(KnowledgeEvaluationReport report, CancellationToken cancellation)
        {
            Saved = report;
            return Task.FromResult(report);
        }

        public Task<KnowledgeEvaluationReport?> FindAsync(string reportId, CancellationToken cancellation) =>
            Task.FromResult(Saved);
    }
}
