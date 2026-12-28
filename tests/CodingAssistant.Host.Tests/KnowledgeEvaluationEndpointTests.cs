using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class KnowledgeEvaluationEndpointTests
{
    [Fact]
    public async Task Evaluation_readback_requires_owner_authentication_and_returns_only_existing_reports()
    {
        using var host = TestHost.Open(knowledgeEnabled: true);
        using var anonymous = host.CreateClient();
        using var owner = host.CreateAuthenticatedClient();
        var id = new string('a', 32);

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/knowledge/evaluations/" + id, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync("/api/knowledge/evaluations/" + id, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Evaluation_corpus_manifest_is_owner_only_and_binds_the_frozen_registry()
    {
        using var host = TestHost.Open(knowledgeEnabled: true);
        using var anonymous = host.CreateClient();
        using var owner = host.CreateAuthenticatedClient();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/knowledge/evaluation-corpus", TestContext.Current.CancellationToken)).StatusCode);

        var response = await owner.GetAsync("/api/knowledge/evaluation-corpus", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var manifest = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("rag-language-expert-v1", manifest.GetProperty("corpusId").GetString());
        Assert.Equal(9, manifest.GetProperty("revision").GetInt32());
        Assert.Equal(29, manifest.GetProperty("caseCount").GetInt32());
        Assert.Equal(5, manifest.GetProperty("languages").GetArrayLength());
        Assert.Equal(11, manifest.GetProperty("caseKinds").GetArrayLength());
        Assert.Equal("React@19.3.1", manifest.GetProperty("frameworks")[0].GetString());
        Assert.Equal("Unity@6000.7.1f1", manifest.GetProperty("frameworks")[1].GetString());
        Assert.Equal("react-best-practices", manifest.GetProperty("profiles")[0].GetString());
        Assert.Equal("typescript-handbook", manifest.GetProperty("profiles")[1].GetString());
    }

    [Fact]
    public async Task Evaluation_readback_preserves_framework_metric_without_retrieval_content()
    {
        using var host = TestHost.Open(knowledgeEnabled: true);
        using var owner = host.CreateAuthenticatedClient();
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();
        var scores = corpus.Cases.Select(subject => KnowledgeEvaluationScoring.Score(subject,
            subject.RelevantChunkKeys.Count == 0
                ? []
                : [new KnowledgeEvaluationHit(subject.RelevantChunkKeys[0], subject.Language, subject.Version,
                    subject.Authority, 100, subject.Framework, subject.FrameworkVersion)])).ToArray();
        var report = KnowledgeEvaluationReport.Compose(corpus, scores, new string('a', 32),
            DateTimeOffset.UtcNow);
        await host.Services.GetRequiredService<IKnowledgeEvaluationStore>().SaveAsync(report,
            TestContext.Current.CancellationToken);

        var response = await owner.GetAsync("/api/knowledge/evaluations/" + report.ReportId,
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var readback = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var reactScore = readback.GetProperty("scores").EnumerateArray()
            .Single(score => score.GetProperty("caseId").GetString() == "react-hooks");

        Assert.Equal(1d, reactScore.GetProperty("frameworkCorrectness").GetDouble());
        Assert.False(reactScore.TryGetProperty("hits", out _));
    }
}
