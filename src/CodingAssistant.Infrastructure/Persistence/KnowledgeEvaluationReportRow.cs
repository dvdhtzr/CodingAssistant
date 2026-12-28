using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>SQLite projection of immutable model-free evaluation evidence.</summary>
public sealed class KnowledgeEvaluationReportRow
{
    public string ReportId { get; set; } = "";
    public string CorpusId { get; set; } = "";
    public int CorpusRevision { get; set; }
    public string CorpusSha256 { get; set; } = "";
    public string ReportSha256 { get; set; } = "";
    public string ScoresJson { get; set; } = "";
    public DateTimeOffset RecordedUtc { get; set; }

    public static KnowledgeEvaluationReportRow From(KnowledgeEvaluationReport report) => new()
    {
        ReportId = report.ReportId,
        CorpusId = report.CorpusId,
        CorpusRevision = report.CorpusRevision,
        CorpusSha256 = report.CorpusSha256,
        ReportSha256 = report.Digest(),
        ScoresJson = JsonSerializer.Serialize(report.Scores),
        RecordedUtc = report.RecordedAt,
    };

    public KnowledgeEvaluationReport ToDomain()
    {
        var scores = JsonSerializer.Deserialize<KnowledgeEvaluationScore[]>(ScoresJson) ??
            throw new DomainException(ErrorCode.InvalidState);
        var report = new KnowledgeEvaluationReport(ReportId, CorpusId, CorpusRevision, CorpusSha256, scores, RecordedUtc).Require();
        if (!Sha256Hex.IsValid(ReportSha256) || report.Digest() != ReportSha256)
            throw new DomainException(ErrorCode.InvalidState);
        return report;
    }
}
