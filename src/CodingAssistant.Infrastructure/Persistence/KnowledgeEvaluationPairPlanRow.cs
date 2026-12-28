using System.Text.Json;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed class KnowledgeEvaluationPairPlanRow
{
    public string PlanId { get; set; } = "";
    public string CorpusSha256 { get; set; } = "";
    public int CorpusRevision { get; set; }
    public string ModelDigest { get; set; } = "";
    public string Task { get; set; } = "";
    public int CharacterBudget { get; set; }
    public string CaseIdsJson { get; set; } = "";
    public string PlanSha256 { get; set; } = "";
    public string State { get; set; } = "Draft";
    public DateTimeOffset? ApprovedUtc { get; set; }

    public static KnowledgeEvaluationPairPlanRow From(KnowledgeEvaluationPairPlan plan) => new()
    {
        PlanId = plan.PlanId,
        CorpusSha256 = plan.CorpusSha256,
        CorpusRevision = plan.CorpusRevision,
        ModelDigest = plan.ModelDigest,
        Task = plan.Task,
        CharacterBudget = plan.CharacterBudget,
        CaseIdsJson = JsonSerializer.Serialize(plan.CaseIds),
        PlanSha256 = plan.Digest(),
        State = "Draft",
    };

    public KnowledgeEvaluationPairPlan ToDomain(KnowledgeEvaluationCorpus corpus)
    {
        var plan = new KnowledgeEvaluationPairPlan(PlanId, CorpusSha256, CorpusRevision, ModelDigest, Task,
            CharacterBudget, JsonSerializer.Deserialize<string[]>(CaseIdsJson) ?? []).Require(corpus);
        if (!Sha256Hex.IsValid(PlanSha256) || plan.Digest() != PlanSha256 ||
            (State is not "Draft" and not "Approved") || (State == "Draft" && ApprovedUtc is not null) ||
            (State == "Approved" && ApprovedUtc is null))
            throw new DomainException(ErrorCode.InvalidState);
        return plan;
    }

    public KnowledgeEvaluationPairPlanSnapshot Snapshot(KnowledgeEvaluationCorpus corpus) =>
        new(ToDomain(corpus), State, ApprovedUtc);
}
