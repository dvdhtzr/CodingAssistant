using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum WebTestRunState
{
    Running,

    /// <summary>The run ended and its result is saved. The result may still be a failure.</summary>
    Recorded,

    /// <summary>Stopped by the owner or by a restart. Nothing is known about the project.</summary>
    Interrupted,
}

/// <summary>The exact programs, container image and check files of a run.</summary>
public sealed record WebTestPins(string NodeSha256, string DockerSha256, string ToolsSha256, string EngineVersion, string ImageDigest);

/// <summary><c>Seen</c> is text from the page and never trusted. The title and the failed step come from the approved list.</summary>
public sealed record WebTestResult(string Id, bool Passed, int? Step, string? Reason, string Seen, string? Title = null,
    WebTestStep? FailedStep = null);

public sealed record WebTestProblem(string Code, string File, string Reference);

/// <summary>What the runner outside the container reported, after it checked the container's own report.</summary>
public sealed record WebTestReport(string Status, IReadOnlyList<WebTestProblem> Problems, IReadOnlyList<WebTestResult> Results,
    string? ContainerId, bool ContainerRemoved, bool CleanupDebt, string? Reason);

/// <summary>
/// One owner-approved run of an approved test list against one exact version of the code, in a new container. A result is
/// evidence about these steps only. It never makes a project verified.
/// </summary>
public sealed class WebTestRun
{
    public static readonly string[] Statuses = ["CHECKS_PASSED_NOT_VERIFIED", "TESTS_FAILED", "BUILD_FAILED", "VERIFICATION_BLOCKED"];

    public static readonly string[] Stages = ["START", "SECURITY", "BUILD", "SANDBOX", "TESTS", "COMPLETE"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // For EF Core materialization only.
    private WebTestRun()
    {
        Id = RunId = ListId = ListSha256 = SourceSha256 = ReviewBindingSha256 = Permission = PinsJson = "";
    }

    /// <summary>Also the name of the attempt in the container journal.</summary>
    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    /// <summary>The engineering run the files came from.</summary>
    public string RunId { get; private set; }

    public string ListId { get; private set; }

    public string ListSha256 { get; private set; }

    public string SourceSha256 { get; private set; }

    public string ReviewBindingSha256 { get; private set; }

    /// <summary>Why this version was allowed to run: a hand-written sample, or one approved generated version.</summary>
    public string Permission { get; private set; }

    public string PinsJson { get; private set; }

    public WebTestRunState State { get; private set; }

    public string? Stage { get; private set; }

    public string? Status { get; private set; }

    public string? ReportJson { get; private set; }

    public bool ContainerRemoved { get; private set; }

    public JobId? JobId { get; private set; }

    public DateTimeOffset StartedUtc { get; private set; }

    public DateTimeOffset? FinishedUtc { get; private set; }

    public WebTestPins Pins => JsonSerializer.Deserialize<WebTestPins>(PinsJson, Json)!;

    public WebTestReport? Report => ReportJson is null ? null : JsonSerializer.Deserialize<WebTestReport>(ReportJson, Json);

    public static WebTestRun Start(SourceSmokeScopeBinding scope, WebTestList list, string permission, WebTestPins pins, DateTimeOffset now)
    {
        if (list.Status != WebTestListStatus.Approved || list.ProjectId != scope.ProjectId || list.PlanSha256 != scope.PlanSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        return new WebTestRun
        {
            Id = HexId.New(),
            ProjectId = scope.ProjectId,
            RunId = scope.RunId,
            ListId = list.Id,
            ListSha256 = list.TestsSha256!,
            SourceSha256 = scope.SourceSha256,
            ReviewBindingSha256 = scope.ReviewBindingSha256,
            Permission = permission,
            PinsJson = JsonSerializer.Serialize(pins, Json),
            State = WebTestRunState.Running,
            StartedUtc = now,
        };
    }

    public void AttachJob(JobId job) => JobId ??= job;

    public void Reach(string stage)
    {
        if (State == WebTestRunState.Running && Stages.Contains(stage, StringComparer.Ordinal))
        {
            Stage = stage;
        }
    }

    /// <summary>Saves the result once. A result that does not fit the approved list counts as a run that proved nothing.</summary>
    public void Record(WebTestReport report, IReadOnlyList<WebTestCase> tests, DateTimeOffset now)
    {
        if (State != WebTestRunState.Running)
        {
            return;
        }

        var kept = Consistent(report, tests)
            ? report with { Results = [.. report.Results.Zip(tests, (r, t) => r with { Title = t.Title, FailedStep = r.Step is { } n ? t.Steps[n - 1] : null })] }
            : report with { Status = "VERIFICATION_BLOCKED", Problems = [], Results = [], Reason = report.Reason ?? "SIMPLE_WEB_REPORT_INVALID" };
        (Status, ReportJson, ContainerRemoved, State, FinishedUtc) =
            (kept.Status, JsonSerializer.Serialize(kept, Json), kept.ContainerRemoved, WebTestRunState.Recorded, now);
    }

    public void Interrupt(DateTimeOffset now)
    {
        if (State == WebTestRunState.Running)
        {
            (State, FinishedUtc) = (WebTestRunState.Interrupted, now);
        }
    }

    private static bool Consistent(WebTestReport report, IReadOnlyList<WebTestCase> tests)
    {
        var usable = report is { Reason: null, ContainerRemoved: true, CleanupDebt: false };
        var complete = report.Results.Count == tests.Count &&
            report.Results.Zip(tests).All(pair => pair.First.Id == pair.Second.Id &&
                (pair.First.Passed ? pair.First.Reason is null : pair.First.Reason is not null && pair.First.Step >= 1 &&
                    pair.First.Step <= pair.Second.Steps.Count));
        return report.Status switch
        {
            "CHECKS_PASSED_NOT_VERIFIED" => usable && complete && report.Problems.Count == 0 && report.Results.All(r => r.Passed),
            "TESTS_FAILED" => usable && complete && report.Problems.Count == 0 && report.Results.Any(r => !r.Passed),
            "BUILD_FAILED" => usable && report.Results.Count == 0 && report.Problems.Count > 0,
            "VERIFICATION_BLOCKED" => report.Results.Count == 0 && report.Problems.Count == 0 && report.Reason is not null,
            _ => false,
        };
    }
}
