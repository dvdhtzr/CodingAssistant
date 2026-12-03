using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

/// <summary>
/// Durable evidence of one recheck of a succeeded repair cycle. The recheck job's state is its lifecycle. Verdicts are
/// written once and never change; a recheck never closes a finding.
/// </summary>
public sealed class RepairRecheck
{
    private RepairRecheck()
    {
        BindingSha256 = "";
        CreatedUtc = DateTimeOffset.UnixEpoch;
        Id = default;
        CycleId = default;
    }

    private RepairRecheck(JobId id, ProjectId projectId, JobId cycleId, string bindingSha256, DateTimeOffset now)
    {
        Id = id;
        ProjectId = projectId;
        CycleId = cycleId;
        BindingSha256 = bindingSha256;
        CreatedUtc = now;
    }

    public JobId Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    /// <summary>The repair cycle's job. At most one recheck exists per cycle.</summary>
    public JobId CycleId { get; private set; }

    public string BindingSha256 { get; private set; }

    public string? VerdictsJson { get; private set; }

    public string? VerdictsSha256 { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset? CompletedUtc { get; private set; }

    public int Revision { get; private set; }

    public static RepairRecheck Create(JobId id, ProjectId projectId, JobId cycleId, string bindingSha256, DateTimeOffset now) =>
        new(id, projectId, cycleId, bindingSha256, now);

    public void Complete(string verdictsJson, string verdictsSha256, DateTimeOffset now)
    {
        if (VerdictsJson is not null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        VerdictsJson = verdictsJson;
        VerdictsSha256 = verdictsSha256;
        CompletedUtc = now;
        Revision++;
    }
}
