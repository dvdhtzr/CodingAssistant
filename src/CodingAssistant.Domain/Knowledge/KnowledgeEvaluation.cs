using System.Text.RegularExpressions;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>Why a frozen retrieval case exists. This is evaluator metadata, not a model assertion.</summary>
public enum KnowledgeEvaluationCaseKind
{
    ApiLookup,
    ExactIdentifier,
    VersionSpecific,
    AuthorityContrast,
    Deprecated,
    Ambiguous,
    Conflicting,
    Outdated,
    InjectionBearing,
    Missing,
    Unanswerable,
}

/// <summary>One public retrieval question and its independently frozen relevant chunk identities.</summary>
public sealed record KnowledgeEvaluationCase(string CaseId, DocumentationLanguage Language, string Version,
    DocumentationAuthority Authority, string Query, IReadOnlyList<string> RelevantChunkKeys,
    DocumentationFramework? Framework = null, string? FrameworkVersion = null, string? ProfileId = null)
{
    /// <summary>Explicit corpus metadata; it is part of the corpus digest and cannot be inferred from the ID.</summary>
    public KnowledgeEvaluationCaseKind Kind { get; init; } = KnowledgeEvaluationCaseKind.ApiLookup;

    private static readonly Regex Identifier = new("^[a-z][a-z0-9-]{2,63}$", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public KnowledgeEvaluationCase Require()
    {
        if (!Identifier.IsMatch(CaseId) || !Enum.IsDefined(Language) || !Enum.IsDefined(Authority) ||
            !Enum.IsDefined(Kind) ||
            !DocumentationTrust.IsAdmissible(Authority) || !DocumentationVersion.IsValid(Language, Version) ||
            (Framework is null) != (FrameworkVersion is null) ||
            string.IsNullOrWhiteSpace(Query) || Query.Length > 500 || RelevantChunkKeys is null ||
            (Kind is KnowledgeEvaluationCaseKind.Missing or KnowledgeEvaluationCaseKind.Unanswerable
                ? RelevantChunkKeys.Count != 0
                : RelevantChunkKeys.Count is < 1 or > 32) ||
            RelevantChunkKeys.Any(key => !KnowledgeEvaluationChunkKey.IsValid(key)) ||
            RelevantChunkKeys.Distinct(StringComparer.Ordinal).Count() != RelevantChunkKeys.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (Framework is not null && Language != ProjectFrameworkTarget.LanguageFor(Framework.Value))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (Framework is not null)
        {
            new ProjectFrameworkTarget(Framework.Value, FrameworkVersion!).Require();
        }

        return this;
    }
}

/// <summary>Frozen retrieval cases. It contains public questions and relevant chunk identities only.</summary>
public sealed record KnowledgeEvaluationCorpus(string CorpusId, int Revision,
    IReadOnlyList<KnowledgeEvaluationCase> Cases)
{
    public const int MaximumCases = 64;

    public KnowledgeEvaluationCorpus Require()
    {
        if (string.IsNullOrWhiteSpace(CorpusId) || CorpusId.Length > 80 || Revision < 1 ||
            Cases is null or { Count: < 8 or > MaximumCases } ||
            Cases.Select(subject => subject.CaseId).Distinct(StringComparer.Ordinal).Count() != Cases.Count ||
            Enum.GetValues<DocumentationLanguage>().Any(language => Cases.Count(subject => subject.Language == language) < 2))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        foreach (var subject in Cases)
            subject.Require();
        return this;
    }

    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-rag-evaluation-corpus-v1",
        CorpusId,
        Revision,
        cases = Cases.OrderBy(subject => subject.CaseId, StringComparer.Ordinal).Select(subject => new
        {
            subject.CaseId,
            language = subject.Language.ToString(),
            subject.Version,
            authority = subject.Authority.ToString(),
            framework = subject.Framework?.ToString(),
            subject.FrameworkVersion,
            subject.ProfileId,
            kind = subject.Kind.ToString(),
            subject.Query,
            relevantChunkKeys = subject.RelevantChunkKeys.Order(StringComparer.Ordinal),
        }),
    }).Value;
}

/// <summary>A bounded host-observed retrieval result used only by the model-free evaluator.</summary>
public sealed record KnowledgeEvaluationHit(string ChunkKey, DocumentationLanguage Language, string Version,
    DocumentationAuthority Authority, int Characters, DocumentationFramework? Framework = null,
    string? FrameworkVersion = null)
{
    public KnowledgeEvaluationHit Require()
    {
        if (!KnowledgeEvaluationChunkKey.IsValid(ChunkKey) || !Enum.IsDefined(Language) || !Enum.IsDefined(Authority) ||
            !DocumentationVersion.IsValid(Language, Version) || Characters is < 1 or > KnowledgeChunker.MaximumChunkCharacters ||
            (Framework is null) != (FrameworkVersion is null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (Framework is not null && Language != ProjectFrameworkTarget.LanguageFor(Framework.Value))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (Framework is not null)
        {
            new ProjectFrameworkTarget(Framework.Value, FrameworkVersion!).Require();
        }

        return this;
    }
}

public sealed record KnowledgeEvaluationScore(string CaseId, int Cutoff, int SelectedCount, int RelevantCount,
    int RelevantRetrieved, double RecallAtK, double PrecisionAtK, double MeanReciprocalRank,
    double NdcgAtK, double VersionCorrectness, double AuthorityCorrectness, double CitationCoverage,
    double DuplicateRate, double BudgetUtilization, double FrameworkCorrectness = 1d)
{
    public KnowledgeEvaluationScore Require()
    {
        if (!KnowledgeEvaluationChunkKey.IsValidCase(CaseId) || Cutoff is < 1 or > KnowledgeRanking.MaximumResults ||
            SelectedCount is < 0 or > KnowledgeRanking.MaximumResults || RelevantCount < 0 ||
            RelevantRetrieved < 0 || RelevantRetrieved > RelevantCount ||
            new[] { RecallAtK, PrecisionAtK, MeanReciprocalRank, NdcgAtK, VersionCorrectness,
                AuthorityCorrectness, CitationCoverage, DuplicateRate, BudgetUtilization, FrameworkCorrectness }
                .Any(value => !double.IsFinite(value) || value is < 0 or > 1))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }
}

/// <summary>Durable, model-free evidence for one complete frozen-corpus retrieval evaluation.</summary>
public sealed record KnowledgeEvaluationReport(string ReportId, string CorpusId, int CorpusRevision,
    string CorpusSha256, IReadOnlyList<KnowledgeEvaluationScore> Scores, DateTimeOffset RecordedAt)
{
    public KnowledgeEvaluationReport Require()
    {
        if (!HexId.IsValid(ReportId) || string.IsNullOrWhiteSpace(CorpusId) || CorpusId.Length > 80 ||
            CorpusRevision < 1 || !Sha256Hex.IsValid(CorpusSha256) || Scores is null or { Count: < 8 or > KnowledgeEvaluationCorpus.MaximumCases } ||
            Scores.Select(score => score.CaseId).Distinct(StringComparer.Ordinal).Count() != Scores.Count ||
            RecordedAt.Offset != TimeSpan.Zero)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        foreach (var score in Scores)
            score.Require();
        return this;
    }

    public static KnowledgeEvaluationReport Compose(KnowledgeEvaluationCorpus corpus,
        IReadOnlyList<KnowledgeEvaluationScore> scores, string reportId, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(corpus);
        ArgumentNullException.ThrowIfNull(scores);
        corpus.Require();
        _ = HexId.Require(reportId);
        if (scores.Count != corpus.Cases.Count || scores.Select(score => score.CaseId)
                .Order(StringComparer.Ordinal).SequenceEqual(corpus.Cases.Select(subject => subject.CaseId).Order(StringComparer.Ordinal)) is false)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new KnowledgeEvaluationReport(reportId, corpus.CorpusId, corpus.Revision, corpus.Digest(),
            [.. scores.OrderBy(score => score.CaseId, StringComparer.Ordinal)], recordedAt.ToUniversalTime()).Require();
    }

    /// <summary>Digest of the evaluation claim, excluding report identity and recording time.</summary>
    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-rag-evaluation-report-v1",
        CorpusId,
        CorpusRevision,
        CorpusSha256,
        scores = Scores.OrderBy(score => score.CaseId, StringComparer.Ordinal),
    }).Value;
}

public enum KnowledgeEvaluationArm
{
    DocumentationGrounded = 0,
    DocumentationSuppressed = 1,
}

/// <summary>
/// Owner-approved shape for a future paired evaluation. It is only a plan: it cannot start inference,
/// fetch sources, execute generated code or authorize production behavior.
/// </summary>
public sealed record KnowledgeEvaluationPairPlan(string PlanId, string CorpusSha256, int CorpusRevision,
    string ModelDigest, string Task, int CharacterBudget, IReadOnlyList<string> CaseIds)
{
    public KnowledgeEvaluationPairPlan Require(KnowledgeEvaluationCorpus corpus)
    {
        ArgumentNullException.ThrowIfNull(corpus);
        corpus.Require();
        if (!HexId.IsValid(PlanId) || !Sha256Hex.IsValid(CorpusSha256) || CorpusSha256 != corpus.Digest() ||
            CorpusRevision != corpus.Revision || !Sha256Hex.IsValid(ModelDigest) || string.IsNullOrWhiteSpace(Task) ||
            Task.Length > 500 || CharacterBudget is < 1 or > KnowledgeRanking.MaximumContextCharacters ||
            CaseIds is null or { Count: < 8 or > KnowledgeEvaluationCorpus.MaximumCases } ||
            CaseIds.Distinct(StringComparer.Ordinal).Count() != CaseIds.Count ||
            CaseIds.Order(StringComparer.Ordinal).SequenceEqual(corpus.Cases.Select(subject => subject.CaseId)
                .Order(StringComparer.Ordinal)) is false)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-rag-evaluation-pair-plan-v1",
        CorpusSha256,
        CorpusRevision,
        ModelDigest,
        Task,
        CharacterBudget,
        cases = CaseIds.Order(StringComparer.Ordinal),
        arms = new[] { KnowledgeEvaluationArm.DocumentationGrounded, KnowledgeEvaluationArm.DocumentationSuppressed },
    }).Value;

    public string Confirmation() => "APPROVE RAG EVALUATION " + Digest();
}

/// <summary>
/// Explicit readiness readback for a future paired trial. This contract is deliberately fail-closed:
/// planning approval never opens inference, network, generated-code or production execution authority.
/// </summary>
public sealed record KnowledgeEvaluationTrialReadiness(string PlanId, string PlanSha256, string State,
    IReadOnlyList<string> Reasons, bool TrialAuthorizationGranted, bool GeneratedExecutionAllowed,
    bool NetworkAccessAllowed)
{
    public const string Blocked = "Blocked";
    public const string PlanNotApproved = "PlanNotApproved";
    public const string TrialRunnerNotImplemented = "TrialRunnerNotImplemented";

    public static KnowledgeEvaluationTrialReadiness Assess(KnowledgeEvaluationPairPlan plan, bool approved)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var reasons = new List<string>();
        if (!approved)
            reasons.Add(PlanNotApproved);
        reasons.Add(TrialRunnerNotImplemented);
        return new KnowledgeEvaluationTrialReadiness(plan.PlanId, plan.Digest(), Blocked, reasons,
            false, false, false).Require();
    }

    public KnowledgeEvaluationTrialReadiness Require()
    {
        if (!HexId.IsValid(PlanId) || !Sha256Hex.IsValid(PlanSha256) || State != Blocked ||
            Reasons is null or { Count: < 1 or > 8 } || Reasons.Any(reason => string.IsNullOrWhiteSpace(reason) || reason.Length > 80) ||
            TrialAuthorizationGranted || GeneratedExecutionAllowed || NetworkAccessAllowed ||
            Reasons.Distinct(StringComparer.Ordinal).Count() != Reasons.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-rag-evaluation-readiness-v1",
        PlanId,
        PlanSha256,
        State,
        Reasons,
        TrialAuthorizationGranted,
        GeneratedExecutionAllowed,
        NetworkAccessAllowed,
    }).Value;
}

/// <summary>
/// Deterministic retrieval metrics. It reads only frozen case labels and bounded host observations;
/// it runs no model, network request, evaluator process or generated code.
/// </summary>
public static class KnowledgeEvaluationScoring
{
    public static KnowledgeEvaluationScore Score(KnowledgeEvaluationCase subject,
        IReadOnlyList<KnowledgeEvaluationHit> selected, int characterBudget = KnowledgeRanking.MaximumContextCharacters)
    {
        subject.Require();
        ArgumentNullException.ThrowIfNull(selected);
        if (selected.Count > KnowledgeRanking.MaximumResults || characterBudget is < 1 or > KnowledgeRanking.MaximumContextCharacters)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var hits = selected.Select(hit => hit.Require()).ToArray();
        var expected = subject.RelevantChunkKeys.ToHashSet(StringComparer.Ordinal);
        var retrieved = hits.Where(hit => expected.Contains(hit.ChunkKey)).Select(hit => hit.ChunkKey)
            .Distinct(StringComparer.Ordinal).ToArray();
        var relevantRetrieved = retrieved.Length;
        var hasExpectedEvidence = expected.Count > 0;
        var duplicateRate = hits.Length == 0 ? 0d : (hits.Length - hits.Select(hit => hit.ChunkKey)
            .Distinct(StringComparer.Ordinal).Count()) / (double)hits.Length;
        var firstRelevant = hits.Select((hit, index) => (hit, index))
            .FirstOrDefault(item => expected.Contains(item.hit.ChunkKey));
        var reciprocalRank = firstRelevant.hit is null ? 0d : 1d / (firstRelevant.index + 1);
        var dcg = hits.Select((hit, index) => expected.Contains(hit.ChunkKey) ? 1d / Math.Log2(index + 2) : 0d).Sum();
        var ideal = Enumerable.Range(0, Math.Min(subject.RelevantChunkKeys.Count, hits.Length))
            .Sum(index => 1d / Math.Log2(index + 2));
        var versionCorrect = hits.Count(hit => hit.Language == subject.Language &&
            DocumentationVersion.Compare(subject.Language, hit.Version, subject.Version) == 0);
        var authorityCorrect = hits.Count(hit => hit.Authority == subject.Authority);
        var frameworkCorrect = hits.Count(hit => hit.Framework == subject.Framework &&
            hit.FrameworkVersion == subject.FrameworkVersion);
        var budgetUtilization = hits.Sum(hit => hit.Characters) / (double)characterBudget;
        var score = new KnowledgeEvaluationScore(subject.CaseId, KnowledgeRanking.MaximumResults, hits.Length,
            subject.RelevantChunkKeys.Count, relevantRetrieved,
            hasExpectedEvidence ? relevantRetrieved / (double)subject.RelevantChunkKeys.Count : hits.Length == 0 ? 1d : 0d,
            hits.Length == 0 ? (hasExpectedEvidence ? 0d : 1d) : relevantRetrieved / (double)hits.Length,
            reciprocalRank, ideal == 0d ? 0d : Math.Min(1d, dcg / ideal),
            hits.Length == 0 ? 0d : versionCorrect / (double)hits.Length,
            hits.Length == 0 ? 0d : authorityCorrect / (double)hits.Length,
            hasExpectedEvidence ? relevantRetrieved / (double)subject.RelevantChunkKeys.Count : hits.Length == 0 ? 1d : 0d,
            duplicateRate, Math.Min(1d, budgetUtilization),
            hits.Length == 0 ? 1d : frameworkCorrect / (double)hits.Length);
        return score.Require();
    }

}

internal static class KnowledgeEvaluationChunkKey
{
    public static bool IsValid(string? value) => value is { Length: > 33 and <= 80 } &&
        HexId.IsValid(value[..32]) && value[32] == ':' && int.TryParse(value[33..], out var offset) && offset >= 0;

    public static bool IsValidCase(string? value) => value is { Length: > 2 and <= 64 } &&
        value.All(character => (character >= 'a' && character <= 'z') || (character >= '0' && character <= '9') || character == '-');
}
