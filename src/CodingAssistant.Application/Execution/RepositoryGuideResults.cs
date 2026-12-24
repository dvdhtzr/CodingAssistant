using System.Globalization;
using CodingAssistant.Application.Atlas;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>Puts the newest saved run into words for the guide. A run the app could not carry out says nothing, so it is left out.</summary>
public sealed class RepositoryGuideResults(IRepositoryRunStore runs) : IGuideRunResults
{
    private const int Newest = 20;

    public async Task<GuideRunResult?> NewestAsync(ProjectId projectId, string importId, CancellationToken cancellation) =>
        (await runs.ListAsync(projectId, importId, Newest, cancellation))
            .FirstOrDefault(r => r.Outcome is RepositoryRunOutcome.Passed or RepositoryRunOutcome.Failed) is { Report: { } report } run
            ? new GuideRunResult(run.StartedUtc, run.Outcome == RepositoryRunOutcome.Passed,
                [.. report.Steps.Where(s => s.Kind != RepositoryStepKind.Safety).Select(Words)])
            : null;

    private static string Words(RepositoryStep step)
    {
        var text = step.Part + ": " + step.Kind switch
        {
            RepositoryStepKind.Download => "package download",
            RepositoryStepKind.Build => "build",
            RepositoryStepKind.Test => "tests",
            _ => "start",
        } + " " + step.Status switch
        {
            RepositoryStepStatus.Passed => "worked",
            RepositoryStepStatus.Failed => "failed",
            RepositoryStepStatus.TimedOut => step.Kind == RepositoryStepKind.Start ? "gave no answer" : "took too long",
            _ => "not tried",
        };
        if (step.Tests is { } tests)
        {
            text += string.Create(CultureInfo.InvariantCulture, $", {tests.Passed} passed, {tests.Failed} failed, {tests.Skipped} skipped");
        }

        return step.Page is not { } page ? text
            : text + string.Create(CultureInfo.InvariantCulture, $", its first page answered with {page.Status}") +
                (page.Title.Length > 0 ? " and is called \u201C" + page.Title + "\u201D" : "");
    }
}
