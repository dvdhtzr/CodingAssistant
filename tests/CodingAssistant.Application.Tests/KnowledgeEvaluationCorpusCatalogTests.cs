using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Application.Tests;

public sealed class KnowledgeEvaluationCorpusCatalogTests
{
    [Fact]
    public void Frozen_language_expert_corpus_is_embedded_versioned_and_complete()
    {
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();

        Assert.Equal("rag-language-expert-v1", corpus.CorpusId);
        Assert.Equal(7, corpus.Revision);
        Assert.Equal(27, corpus.Cases.Count);
        Assert.Equal(5, corpus.Cases.Select(subject => subject.Language).Distinct().Count());
        Assert.Equal(corpus.Cases.Count, corpus.Cases.Select(subject => subject.Query).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(corpus.Cases.Where(subject => subject.RelevantChunkKeys.Count > 0)
            .SelectMany(subject => subject.RelevantChunkKeys).Count(),
            corpus.Cases.Where(subject => subject.RelevantChunkKeys.Count > 0)
                .SelectMany(subject => subject.RelevantChunkKeys).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(KnowledgeEvaluationCaseKind.ExactIdentifier, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.VersionSpecific, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.AuthorityContrast, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.Deprecated, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.Ambiguous, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.Conflicting, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.Outdated, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.InjectionBearing, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.Missing, corpus.Cases.Select(subject => subject.Kind));
        Assert.Contains(KnowledgeEvaluationCaseKind.Unanswerable, corpus.Cases.Select(subject => subject.Kind));
        var reactCases = corpus.Cases.Where(subject => subject.Framework == DocumentationFramework.React).ToArray();
        Assert.Equal(2, reactCases.Length);
        Assert.All(reactCases, subject =>
        {
            Assert.Equal(DocumentationLanguage.JavaScript, subject.Language);
            Assert.Equal("19.3.1", subject.FrameworkVersion);
            Assert.Equal(DocumentationAuthority.OfficialEcosystem, subject.Authority);
        });
        var unityCases = corpus.Cases.Where(subject => subject.Framework == DocumentationFramework.Unity).ToArray();
        Assert.Equal(8, unityCases.Length);
        Assert.All(unityCases, subject =>
        {
            Assert.Equal(DocumentationLanguage.CSharp, subject.Language);
            Assert.Equal("6000.7.1f1", subject.FrameworkVersion);
            Assert.Equal(DocumentationAuthority.OfficialGuide, subject.Authority);
        });
        Assert.Equal(["React@19.3.1", "Unity@6000.7.1f1"], KnowledgeEvaluationCorpusCatalog.Manifest().Frameworks);
        Assert.All(corpus.Cases.Where(subject => subject.Kind is not (KnowledgeEvaluationCaseKind.Missing or
            KnowledgeEvaluationCaseKind.Unanswerable)), subject => Assert.NotEmpty(subject.RelevantChunkKeys));
        Assert.All(corpus.Cases.Where(subject => subject.Kind is KnowledgeEvaluationCaseKind.Missing or
            KnowledgeEvaluationCaseKind.Unanswerable), subject => Assert.Empty(subject.RelevantChunkKeys));
        Assert.All(corpus.Cases, subject =>
        {
            var profiles = subject.Framework is { } framework
                ? DocumentationSourceRegistry.For(subject.Language, subject.Version, framework,
                    subject.FrameworkVersion!)
                : DocumentationSourceRegistry.For(subject.Language, subject.Version);
            Assert.Contains(profiles, profile => profile.Framework == subject.Framework &&
                profile.FrameworkVersion == subject.FrameworkVersion && profile.Authority == subject.Authority);
        });
        Assert.Equal(corpus.Digest(), KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus().Digest());
    }
}
