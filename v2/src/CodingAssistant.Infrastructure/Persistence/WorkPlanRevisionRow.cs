using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>One stored operational work plan revision. Owned by <see cref="EfWorkPlanStore"/>.</summary>
public sealed class WorkPlanRevisionRow
{
    public WorkPlanRevisionRow(ProjectId projectId, int revision, string packagesJson, DateTimeOffset createdUtc)
    {
        ProjectId = projectId;
        Revision = revision;
        PackagesJson = packagesJson;
        CreatedUtc = createdUtc;
    }

    private WorkPlanRevisionRow()
    {
        PackagesJson = "";
    }

    public ProjectId ProjectId { get; private set; }

    public int Revision { get; private set; }

    public string PackagesJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }
}
