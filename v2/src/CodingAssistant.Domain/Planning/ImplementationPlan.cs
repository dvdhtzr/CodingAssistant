using System.Text.Json;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Planning;

public enum ImplementationPlanStatus
{
    Proposed,
    Approved,
    Superseded,
}

/// <summary>
/// One immutable Technical Lead plan revision (v1 <c>implementation_plans</c>), bound to the exact
/// approved specification and architecture. Owner approval names the exact plan hash. Approval is
/// planning only, never execution consent.
/// </summary>
public sealed class ImplementationPlan
{
    public const int SchemaVersion = 1;

    public static readonly StateMachine<ImplementationPlanStatus> Transitions = new([
        (ImplementationPlanStatus.Proposed, ImplementationPlanStatus.Approved),
        (ImplementationPlanStatus.Proposed, ImplementationPlanStatus.Superseded),
        (ImplementationPlanStatus.Approved, ImplementationPlanStatus.Superseded),
    ]);

    // For EF Core materialization only.
    private ImplementationPlan()
    {
        SpecificationSha256 = ArchitectureSha256 = Model = OutlineJson = PlanSha256 = "";
    }

    public ProjectId ProjectId { get; private set; }

    public int Revision { get; private set; }

    public int SpecificationVersion { get; private set; }

    public string SpecificationSha256 { get; private set; }

    public string ArchitectureSha256 { get; private set; }

    public string Model { get; private set; }

    public string OutlineJson { get; private set; }

    public string PlanSha256 { get; private set; }

    public ImplementationPlanStatus Status { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset? ApprovedUtc { get; private set; }

    public ImplementationOutline Outline =>
        JsonSerializer.Deserialize<ImplementationOutline>(OutlineJson)
        ?? throw new InvalidOperationException("Stored implementation plan outline is invalid.");

    internal static ImplementationPlan Propose(ProjectId projectId, int revision, int specificationVersion,
        string specificationSha256, string architectureSha256, string model, ImplementationOutline outline, DateTimeOffset now)
    {
        var safe = ImplementationOutline.Validate(outline);
        var hash = CanonicalJson.Hash(new
        {
            schemaVersion = SchemaVersion,
            projectId = projectId.Value,
            revision,
            specificationVersion,
            specificationSha256,
            architectureSha256,
            model,
            outline = safe,
        });
        return new ImplementationPlan
        {
            ProjectId = projectId,
            Revision = revision,
            SpecificationVersion = specificationVersion,
            SpecificationSha256 = specificationSha256,
            ArchitectureSha256 = architectureSha256,
            Model = ModelName.Require(model),
            OutlineJson = JsonSerializer.Serialize(safe),
            PlanSha256 = hash.Value,
            Status = ImplementationPlanStatus.Proposed,
            CreatedUtc = now,
        };
    }

    internal void Approve(DateTimeOffset now)
    {
        Status = Transitions.Move(Status, ImplementationPlanStatus.Approved);
        ApprovedUtc = now;
    }

    internal void Supersede() => Status = Transitions.Move(Status, ImplementationPlanStatus.Superseded);
}
