using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class RepositoryRunTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static readonly RepositoryTarget Api = new("Api", RepositoryTool.DotNet, "Api/Api.csproj", true, false);

    private static readonly RepositoryTarget Tests = new("Tests", RepositoryTool.DotNet, "Tests/Tests.csproj", true, true);

    private static RepositoryRun Started()
    {
        var import = AtlasImport.Create(HexId.New(), ProjectId.New(), new GitHubCommit("a", "b", new string('a', 40)), new string('b', 64),
            "Full", 1, 0, "{}", Now);
        var run = RepositoryRun.Start(import, new string('c', 64), "repository:a/b", [Api, Tests], Now);
        run.EnterDocker();
        return run;
    }

    private static RepositoryStep Step(RepositoryStepKind kind, string part, RepositoryStepStatus status = RepositoryStepStatus.Passed) =>
        new(kind, part, status, 1, "", null, []);

    private static List<RepositoryStep> Steps(RepositoryStepStatus last = RepositoryStepStatus.Passed) =>
    [
        Step(RepositoryStepKind.Safety, ""), Step(RepositoryStepKind.Download, "Api"), Step(RepositoryStepKind.Build, "Api"),
        Step(RepositoryStepKind.Download, "Tests"), Step(RepositoryStepKind.Build, "Tests"), Step(RepositoryStepKind.Test, "Tests", last),
    ];

    private static RepositoryRun Recorded(List<RepositoryStep> steps, bool cleaned = true, string? reason = null)
    {
        var run = Started();
        run.Record(new RepositoryRunReport(steps, cleaned, reason), Now);
        return run;
    }

    [Fact]
    public void The_outcome_follows_from_the_steps()
    {
        Assert.Equal((RepositoryRunOutcome.Passed, true), (Recorded(Steps()).Outcome, Recorded(Steps()).ContainersRemoved));
        Assert.Equal(RepositoryRunOutcome.Failed, Recorded(Steps(RepositoryStepStatus.Failed)).Outcome);
        Assert.Equal(RepositoryRunOutcome.Failed, Recorded(Steps(RepositoryStepStatus.TimedOut)).Outcome);
        Assert.Equal(RepositoryRunOutcome.Failed, Recorded(Steps(RepositoryStepStatus.Skipped)).Outcome);
    }

    [Fact]
    public void A_report_that_does_not_cover_what_was_approved_proves_nothing()
    {
        var missing = Steps();
        missing.RemoveAt(5);
        var unsafeRun = Steps();
        unsafeRun[0] = Step(RepositoryStepKind.Safety, "", RepositoryStepStatus.Failed);

        Assert.Equal((RepositoryRunOutcome.Blocked, "REPORT_INCOMPLETE"), (Recorded(missing).Outcome, Recorded(missing).Report!.Reason));
        Assert.Equal(RepositoryRunOutcome.Blocked, Recorded(unsafeRun).Outcome);
        Assert.Equal(RepositoryRunOutcome.Blocked, Recorded([]).Outcome);
        Assert.Equal(RepositoryRunOutcome.Blocked, Recorded(Steps(), reason: "ESCAPE_NOT_BLOCKED").Outcome);
    }

    [Fact]
    public void A_part_that_was_to_be_started_needs_its_start_in_the_report()
    {
        var import = AtlasImport.Create(HexId.New(), ProjectId.New(), new GitHubCommit("a", "b", new string('a', 40)), new string('b', 64),
            "Full", 1, 0, "{}", Now);
        RepositoryRunOutcome? Outcome(params RepositoryStep[] last)
        {
            var run = RepositoryRun.Start(import, new string('c', 64), "repository:a/b", [Api with { Port = 5000 }], Now);
            run.Record(new RepositoryRunReport([.. Steps().Take(3), .. last], true, null), Now);
            return run.Outcome;
        }

        Assert.Equal(RepositoryRunOutcome.Blocked, Outcome());
        Assert.Equal(RepositoryRunOutcome.Passed, Outcome(Step(RepositoryStepKind.Start, "Api")));
        Assert.Equal(RepositoryRunOutcome.Failed, Outcome(Step(RepositoryStepKind.Start, "Api", RepositoryStepStatus.TimedOut)));
    }

    [Fact]
    public void A_run_whose_containers_may_still_exist_says_so()
    {
        var run = Recorded(Steps(), cleaned: false);

        Assert.Equal((RepositoryRunOutcome.Blocked, false), (run.Outcome, run.ContainersRemoved));
        run.ConfirmRemoved();
        Assert.True(run.ContainersRemoved);
    }

    [Fact]
    public void An_ended_run_does_not_change_any_more()
    {
        var run = Started();
        run.Interrupt(Now);
        run.Record(new RepositoryRunReport(Steps(), true, null), Now);
        run.Reach(RepositoryStepKind.Build, "Api");

        Assert.Equal((RepositoryRunState.Interrupted, null, null, false), (run.State, run.Outcome, run.Step, run.ContainersRemoved));
        Assert.Throws<DomainException>(run.EnterDocker);
    }
}
