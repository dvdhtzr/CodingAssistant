using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Execution;

/// <summary>Owner of the test lists and test runs. Each call is its own transaction.</summary>
public interface IWebTestStore
{
    Task<WebTestList?> LatestListAsync(ProjectId projectId, string planSha256, CancellationToken cancellation);

    Task<WebTestList?> FindListAsync(ProjectId projectId, string listId, CancellationToken cancellation);

    /// <summary>False when another list of this project is being written.</summary>
    Task<bool> TryAddAsync(WebTestList list, CancellationToken cancellation);

    Task<WebTestList> UpdateListAsync(ProjectId projectId, string listId, Action<WebTestList> change, CancellationToken cancellation);

    Task<IReadOnlyList<WebTestRun>> RunsAsync(ProjectId projectId, int limit, CancellationToken cancellation);

    Task<WebTestRun?> FindRunAsync(ProjectId projectId, string runId, CancellationToken cancellation);

    /// <summary>False when a run of any project is still going. Containers run one at a time on this computer.</summary>
    Task<bool> TryAddAsync(WebTestRun run, CancellationToken cancellation);

    Task<WebTestRun> UpdateRunAsync(ProjectId projectId, string runId, Action<WebTestRun> change, CancellationToken cancellation);

    /// <summary>Ends everything a previous process left unfinished. Nothing is started again.</summary>
    Task RecoverAsync(DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>Whether this computer may start the test container, from the last passed Docker safety check.</summary>
public sealed record WebTestReadiness(bool Ready, string? Reason, DateTimeOffset? CheckedUtc, WebTestPins? Pins);

public sealed record WebTestRunRequest(string AttemptId, string Origin, string SourceSha256, IReadOnlyList<EngineeringSourceFile> Files,
    string TestsJson, WebTestPins Pins);

/// <summary>
/// The only way to a container for project files. It refuses every version that is not on the list of allowed versions,
/// whatever the caller says, and it refuses to start after a Docker or Node.js update until the safety check passed again.
/// </summary>
public interface IWebTestRunner
{
    WebTestReadiness Readiness();

    /// <summary>Why this exact version may run, or null when it may not.</summary>
    string? PermissionFor(string sourceSha256);

    Task<WebTestReport> RunAsync(WebTestRunRequest request, Func<string, Task> onStage, CancellationToken cancellation);
}

public sealed record WebTestListRequest(ProjectId ProjectId, string Model, string? ModelDigest, string ReferenceId, string SourceSha256,
    string Objective, string ApprovedSpecification, IReadOnlyList<QaCriterion> Criteria, string VisibleNames);

/// <summary>QA writes the proposal (implemented in the Agents project). It cannot run or approve anything.</summary>
public interface IWebTestListWriter
{
    Task<IReadOnlyList<WebTestCase>> WriteAsync(WebTestListRequest request, CancellationToken cancellation);
}

public sealed record WebTestListJob(string ProjectId, string ListId);

public sealed record WebTestRunJob(string ProjectId, string RunId);

public sealed record ProposeWebTestsRequest(string RunId, string SourceSha256);

public sealed record ApproveWebTestsRequest(string TestsSha256, IReadOnlyList<WebTestCase> Tests);

/// <summary>The owner's approval of one run: these tests, this exact version, inside the container only.</summary>
public sealed record StartWebTestRunRequest(string ListId, string TestsSha256, string RunId, string SourceSha256,
    string ReviewBindingSha256, bool AcceptContainerRun);

/// <summary>What the owner sees. <c>Permission</c> is null while this version may not run.</summary>
public sealed record WebTestPage(SourceSmokeScopeBinding? Scope, WebTestReadiness Readiness, string? Permission, WebTestList? List,
    IReadOnlyList<WebTestRun> Runs);
