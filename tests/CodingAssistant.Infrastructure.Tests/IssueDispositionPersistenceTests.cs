using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Review;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class IssueDispositionPersistenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IIssueDispositionStore Store => db.Get<IIssueDispositionStore>();

    private async Task<ProjectId> SeedProjectAsync()
    {
        var project = Project.Create(HexId.New(), "Dispositions", "objective", Now);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.Projects.Add(project);
        await context.SaveChangesAsync(Token);
        return project.Id;
    }

    private static IssueDispositionRecord Record(int revision, string rationale = "Reviewed for this slice.") =>
        new("issue-1", revision, "Dispose", rationale, "owner", Sha256Hex.Of("references").Value);

    [Fact]
    public async Task Appended_disposition_reads_back_with_its_revision_decision_and_references_digest()
    {
        var project = await SeedProjectAsync();
        var record = Record(1);

        await Store.AppendAsync(project, record, Token);

        Assert.Equal(record, Assert.Single(await Store.HistoryAsync(project, "issue-1", Token)));
    }

    [Fact]
    public async Task History_keeps_every_revision_in_order_and_never_rewrites_an_earlier_row()
    {
        var project = await SeedProjectAsync();
        await Store.AppendAsync(project, Record(1, "first rationale"), Token);
        await Store.AppendAsync(project, Record(2, "second rationale"), Token);

        var history = await Store.HistoryAsync(project, "issue-1", Token);

        Assert.Equal([1, 2], history.Select(r => r.Revision));
        Assert.Equal("first rationale", history[0].Rationale);
    }

    [Fact]
    public async Task Second_append_at_an_existing_revision_is_refused_as_stale_and_writes_nothing()
    {
        var project = await SeedProjectAsync();
        await Store.AppendAsync(project, Record(1), Token);

        var error = await Assert.ThrowsAsync<DomainException>(() => Store.AppendAsync(project, Record(1), Token));

        Assert.Equal(ErrorCode.StaleRevision.Code, error.Message);
        Assert.Single(await Store.HistoryAsync(project, "issue-1", Token));
    }

    [Fact]
    public async Task History_is_isolated_by_project()
    {
        var owner = await SeedProjectAsync();
        var other = await SeedProjectAsync();
        await Store.AppendAsync(owner, Record(1), Token);

        Assert.Empty(await Store.HistoryAsync(other, "issue-1", Token));
    }

    [Fact]
    public async Task Deleting_a_project_removes_its_disposition_rows()
    {
        var project = await SeedProjectAsync();
        await Store.AppendAsync(project, Record(1), Token);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Remove(await context.Projects.SingleAsync(p => p.Id == project, Token));
            await context.SaveChangesAsync(Token);
        }

        await using var check = await db.Contexts.CreateDbContextAsync(Token);
        Assert.Equal(0, await check.IssueDispositions.CountAsync(d => d.ProjectId == project, Token));
    }

    [Fact]
    public async Task Lookup_of_an_issue_that_does_not_exist_in_an_empty_project_is_null()
    {
        var project = await SeedProjectAsync();

        Assert.Null(await Store.FindIssueAsync(project, "issue-missing", Token));
    }
}
