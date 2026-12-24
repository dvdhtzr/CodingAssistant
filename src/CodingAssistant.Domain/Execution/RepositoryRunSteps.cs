using CodingAssistant.Domain.Atlas;

namespace CodingAssistant.Domain.Execution;

public enum RepositoryTool
{
    DotNet,
    Node,
}

public enum RepositoryStepKind
{
    /// <summary>The app's own attempts to get out of the containers. All of them must fail before any project code runs.</summary>
    Safety,
    Download,
    Build,
    Test,

    /// <summary>The part was started next to the others, and a browser in a container opened it.</summary>
    Start,
}

public enum RepositoryStepStatus
{
    Passed,
    Failed,
    TimedOut,

    /// <summary>Not tried, because a step it needs did not pass.</summary>
    Skipped,
}

/// <summary>One part of a project that a run builds and, when it has tests, tests.</summary>
/// <remarks><c>Port</c> is set for a part that is started and opened after everything was built.</remarks>
public sealed record RepositoryTarget(string Name, RepositoryTool Tool, string Path, bool Build, bool Test, int? Port = null, string? Script = null);

/// <summary>
/// What one step did. The output and the test counts come from the project's own programs, so they are what the project
/// says about itself. A project could print anything.
/// </summary>
public sealed record RepositoryStep(RepositoryStepKind Kind, string Part, RepositoryStepStatus Status, int Seconds, string Output,
    TestCounts? Tests, IReadOnlyList<string> FailedTests, RepositoryPage? Page = null);

/// <summary>What a browser in the container saw. <c>Jpeg</c> is null when no picture could be taken.</summary>
public sealed record RepositoryPage(int Status, string Title, byte[]? Jpeg);

public sealed record TestCounts(int Passed, int Failed, int Skipped);

/// <summary><c>Reason</c> is set when the run could not be carried out. Then the steps say nothing about the project.</summary>
public sealed record RepositoryRunReport(IReadOnlyList<RepositoryStep> Steps, bool CleanedUp, string? Reason);

public static class RepositoryTargets
{
    public const int Max = 12;

    /// <summary>
    /// The parts worth building: those that start or test something. A library is built by the part that uses it, and a
    /// part that cannot run in a container is left out.
    /// </summary>
    public static IReadOnlyList<RepositoryTarget> Of(RunPlan plan) =>
        [.. plan.Parts.Where(p => !p.Stopped && p.Role != RunPartRole.Library && (p.Build ?? p.Test) is not null)
            .Select(p => new RepositoryTarget(p.Name, p.Tool.StartsWith(".NET", StringComparison.Ordinal) ? RepositoryTool.DotNet : RepositoryTool.Node,
                p.Path, p.Build is not null, p.Test is not null, p.Role == RunPartRole.Web && p.Start is not null ? p.Port : null,
                p.Start == "npm run dev" ? "dev" : p.Start == "npm run start" ? "start" : null))
            .Take(Max)];
}
