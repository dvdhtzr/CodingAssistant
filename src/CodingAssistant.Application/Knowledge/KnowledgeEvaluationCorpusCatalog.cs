using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

public sealed record KnowledgeEvaluationCorpusManifest(string CorpusId, int Revision, string CorpusSha256,
    string RegistrySha256, int CaseCount, IReadOnlyList<string> Languages,
    IReadOnlyList<KnowledgeEvaluationCaseKind> CaseKinds, IReadOnlyList<string> Frameworks,
    IReadOnlyList<string> Profiles);

/// <summary>Loads the repository-owned retrieval evaluation corpus; it never fetches or mutates it.</summary>
public static class KnowledgeEvaluationCorpusCatalog
{
    private const string ResourceName = "Knowledge.EvaluationCorpus.rag-language-expert-v1.json";
    private static readonly KnowledgeEvaluationCaseKind[] RequiredKinds =
        Enum.GetValues<KnowledgeEvaluationCaseKind>();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 8,
        Converters = { new JsonStringEnumConverter() },
    };

    public static KnowledgeEvaluationCorpus LoadFrozenLanguageExpertCorpus()
    {
        using var stream = typeof(KnowledgeEvaluationCorpusCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Missing embedded evaluation corpus: {ResourceName}");
        var document = JsonSerializer.Deserialize<Document>(stream, Json)
            ?? throw new InvalidOperationException("Evaluation corpus is empty.");
        if (!Sha256Hex.IsValid(document.RegistryDigest) ||
            !string.Equals(document.RegistryDigest, DocumentationSourceRegistry.Digest(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Evaluation corpus registry binding is stale.");
        }

        var corpus = new KnowledgeEvaluationCorpus(document.CorpusId, document.Revision, document.Cases).Require();
        var presentKinds = corpus.Cases.Select(subject => subject.Kind).ToHashSet();
        if (RequiredKinds.Any(kind => !presentKinds.Contains(kind)))
            throw new InvalidOperationException("Evaluation corpus is missing a required case kind.");
        if (corpus.Cases.Select(subject => subject.Query).Distinct(StringComparer.Ordinal).Count() != corpus.Cases.Count)
            throw new InvalidOperationException("Evaluation corpus contains duplicate query text.");
        var answerableKeys = corpus.Cases.Where(subject => subject.RelevantChunkKeys.Count > 0)
            .SelectMany(subject => subject.RelevantChunkKeys).ToArray();
        if (answerableKeys.Distinct(StringComparer.Ordinal).Count() != answerableKeys.Length)
            throw new InvalidOperationException("Evaluation corpus reuses a relevant chunk across cases.");

        foreach (var subject in corpus.Cases)
        {
            var profiles = subject.Framework is { } framework
                ? DocumentationSourceRegistry.For(subject.Language, subject.Version, framework,
                    subject.FrameworkVersion!)
                : DocumentationSourceRegistry.For(subject.Language, subject.Version);
            var applicable = subject.ProfileId is { } profileId
                ? profiles.FirstOrDefault(profile => profile.ProfileId == profileId)
                : subject.Framework is { } frameworkLayer
                ? profiles.FirstOrDefault(profile => profile.Framework == frameworkLayer &&
                    profile.FrameworkVersion == subject.FrameworkVersion)
                : profiles.FirstOrDefault(profile => profile.Framework is null &&
                    profile.Authority == subject.Authority);
            if (applicable is null || applicable.Authority != subject.Authority ||
                (subject.ProfileId is not null && (applicable.Language != subject.Language ||
                    !applicable.Serves(subject.Language, subject.Version))))
                throw new InvalidOperationException($"Evaluation case is not served by the reviewed registry: {subject.CaseId}");
        }

        return corpus;
    }

    public static KnowledgeEvaluationCorpusManifest Manifest()
    {
        var corpus = LoadFrozenLanguageExpertCorpus();
        return new KnowledgeEvaluationCorpusManifest(corpus.CorpusId, corpus.Revision, corpus.Digest(),
            DocumentationSourceRegistry.Digest(), corpus.Cases.Count,
            [.. corpus.Cases.Select(subject => subject.Language.ToString()).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)],
            [.. corpus.Cases.Select(subject => subject.Kind).Distinct().Order()],
            [.. corpus.Cases.Where(subject => subject.Framework is not null)
                .Select(subject => subject.Framework + "@" + subject.FrameworkVersion)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. corpus.Cases.Where(subject => subject.ProfileId is not null)
                .Select(subject => subject.ProfileId!)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }

    private sealed record Document(string CorpusId, int Revision, string RegistryDigest,
        IReadOnlyList<KnowledgeEvaluationCase> Cases);
}
