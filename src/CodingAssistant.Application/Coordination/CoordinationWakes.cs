using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Coordination;

/// <summary>Only invoked after an actual committed owner decision or durable job success.
/// This is not a polling loop, a retry mechanism or an owner approval.</summary>
public interface ICoordinationPlanningWake
{
    Task AfterCommitAsync(ProjectId project);
}

/// <summary>Continues a coordinated source grant after one of its jobs is durably successful.</summary>
public interface ICoordinationSourceWake
{
    Task AfterSucceededAsync(JobContext job);
}
