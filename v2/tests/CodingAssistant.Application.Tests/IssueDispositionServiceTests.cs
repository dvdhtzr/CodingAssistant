using System.Reflection;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Tests;

public sealed class IssueDispositionServiceTests
{
    private static EngineeringIssue Issue(string id, string category = "Architecture") =>
        new(id,
            new EngineeringFinding("LeadSoftwareEngineer", "index.html", "sha", "Minor", category, 1, "requirement",
                "evidence", "recommendation", null, null, null),
            [new EngineeringFindingReference("review-1", "index.html", 0, "sha", "lease-1", "response-1", true, true)]);

    private static IssueDispositionCommand Command(string issueId = "issue-1", int expectedRevision = 0,
        bool ownerAuthorized = true, string rationale = "Reviewed: the layering is acceptable for this slice.") =>
        new(issueId, rationale, expectedRevision, ownerAuthorized);

    private static (IssueDispositionService Service, FakeDispositionStore Store, RecordingNotifier Notifier) Build(
        params EngineeringIssue[] issues)
    {
        var store = new FakeDispositionStore(issues);
        var notifier = new RecordingNotifier();
        return (new IssueDispositionService(store, notifier), store, notifier);
    }

    [Fact]
    public async Task Owner_disposition_of_an_eligible_issue_appends_one_revision_and_notifies_once()
    {
        var issue = Issue("issue-1");
        var (service, store, notifier) = Build(issue);
        var project = ProjectId.New();

        var record = await service.DisposeAsync(project, Command(), CancellationToken.None);

        Assert.Equal(1, record.Revision);
        Assert.Equal("Dispose", record.Decision);
        Assert.Equal("owner", record.OwnerId);
        Assert.Equal(IssueDispositionState.ReferencesDigest(issue), record.ReferencesSha256);
        Assert.Single(store.Records);
        Assert.Single(notifier.Notified);
    }

    [Fact]
    public async Task Disposition_without_owner_authorization_is_refused_before_any_read_or_write()
    {
        var (service, store, notifier) = Build(Issue("issue-1"));

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            service.DisposeAsync(ProjectId.New(), Command(ownerAuthorized: false), CancellationToken.None));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
        Assert.Empty(store.Records);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Disposition_of_an_unknown_issue_is_not_found_and_writes_nothing()
    {
        var (service, store, notifier) = Build(Issue("issue-1"));

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            service.DisposeAsync(ProjectId.New(), Command("issue-missing"), CancellationToken.None));

        Assert.Equal(ErrorCode.NotFound.Code, error.Message);
        Assert.Empty(store.Records);
        Assert.Empty(notifier.Notified);
    }

    [Theory]
    [InlineData("Correctness")]
    [InlineData("Security")]
    [InlineData("Performance")]
    [InlineData("Testability")]
    public async Task Non_static_issue_is_refused_and_writes_nothing(string category)
    {
        var (service, store, notifier) = Build(Issue("issue-1", category));

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            service.DisposeAsync(ProjectId.New(), Command(), CancellationToken.None));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
        Assert.Empty(store.Records);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Blank_rationale_is_refused_and_writes_nothing()
    {
        var (service, store, notifier) = Build(Issue("issue-1"));

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            service.DisposeAsync(ProjectId.New(), Command(rationale: "  "), CancellationToken.None));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
        Assert.Empty(store.Records);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Stale_expected_revision_is_refused_and_writes_nothing()
    {
        var issue = Issue("issue-1");
        var (service, store, notifier) = Build(issue);
        store.Records.Add(new IssueDispositionRecord("issue-1", 1, "Dispose", "earlier", "owner",
            IssueDispositionState.ReferencesDigest(issue)));

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            service.DisposeAsync(ProjectId.New(), Command(expectedRevision: 0), CancellationToken.None));

        Assert.Equal(ErrorCode.StaleRevision.Code, error.Message);
        Assert.Single(store.Records);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public void Disposition_service_takes_no_model_or_agent_dependency()
    {
        var parameters = typeof(IssueDispositionService).GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single().GetParameters();

        Assert.DoesNotContain(parameters, p =>
            (p.ParameterType.Namespace ?? "").Contains("Inference", StringComparison.Ordinal) ||
            (p.ParameterType.Namespace ?? "").Contains("Agents", StringComparison.Ordinal));
    }

    private sealed class FakeDispositionStore(IReadOnlyList<EngineeringIssue> issues) : IIssueDispositionStore
    {
        public List<IssueDispositionRecord> Records { get; } = [];

        public Task<EngineeringIssue?> FindIssueAsync(ProjectId project, string issueId, CancellationToken cancellation) =>
            Task.FromResult(issues.SingleOrDefault(issue => issue.Id == issueId));

        public Task<IReadOnlyList<IssueDispositionRecord>> HistoryAsync(ProjectId project, string issueId,
            CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<IssueDispositionRecord>>(Records.Where(r => r.IssueId == issueId).ToArray());

        public Task AppendAsync(ProjectId project, IssueDispositionRecord record, CancellationToken cancellation)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }
}
