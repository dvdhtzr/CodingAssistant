using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>One stored operational work plan revision of one approved plan. Owned by <see cref="EfWorkPlanStore"/>.</summary>
public sealed class WorkPlanRevisionRow
{
    public WorkPlanRevisionRow(ProjectId projectId, string planSha256, int revision, string packagesJson, DateTimeOffset createdUtc)
    {
        ProjectId = projectId;
        PlanSha256 = planSha256;
        Revision = revision;
        PackagesJson = packagesJson;
        CreatedUtc = createdUtc;
    }

    private WorkPlanRevisionRow()
    {
        PlanSha256 = "";
        PackagesJson = "";
    }

    public ProjectId ProjectId { get; private set; }

    /// <summary>The approved plan this graph was derived from.</summary>
    public string PlanSha256 { get; private set; }

    public int Revision { get; private set; }

    public string PackagesJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }
}
