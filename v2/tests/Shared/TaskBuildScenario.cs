using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Tests.Shared;

/// <summary>Builds source-only draft fixtures without a model or executable job.</summary>
internal static class TaskBuildScenario
{
    public static ProjectDraftState Completed(PlanningState planning, DateTimeOffset now, params string[] paths)
    {
        var spec = planning.Specification!;
        var draft = ProjectDraftState.Admit(planning, spec.Version, spec.Sha256, null, now);
        foreach (var path in paths)
        {
            draft.SaveFile(new PlannedProjectFile(path, "Fixture source file"), "Fixture source text", now);
        }

        draft.Finish(success: true, null, now);
        return draft;
    }
}
