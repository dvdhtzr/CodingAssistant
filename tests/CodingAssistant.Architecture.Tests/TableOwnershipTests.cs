using System.Text.RegularExpressions;

namespace CodingAssistant.Architecture.Tests;

/// <summary>
/// Two tables are shared by every module, so each has one writer (ADR V2-001 §5). Other stores call that writer inside
/// their own transaction instead of writing the table themselves.
/// </summary>
public sealed partial class TableOwnershipTests
{
    [Fact]
    public void Only_the_job_table_owners_write_jobs() =>
        AssertOnly(JobWrite(), ["EfCollaborationDecisionStore.cs", "EfDelegatedTriageStore.cs", "EfJobStore.cs", "JobTable.cs"]);

    [Fact]
    public void Only_the_job_store_changes_a_saved_job() =>
        AssertOnly(JobTransition(), ["EfJobStore.cs"]);

    [Fact]
    public void Only_the_activity_log_writes_events() =>
        AssertOnly(ActivityWrite(), ["ActivityLog.cs", "EfCollaborationDecisionStore.cs", "EfDelegatedTriageStore.cs"]);

    [Theory]
    [InlineData("context.Jobs.Add(job);", true)]
    [InlineData("db.Jobs.Where(j => j.Id == id)\n    .ExecuteDeleteAsync(token);", true)]
    [InlineData("await db.Jobs.AnyAsync(j => j.Id == id); db.Grants.Add(grant);", false)]
    public void The_job_rule_recognises_a_write(string code, bool write) => Assert.Equal(write, JobWrite().IsMatch(code));

    private static void AssertOnly(Regex write, string[] owners)
    {
        var writers = new[] { "CodingAssistant.Infrastructure", "CodingAssistant.NativePilot" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"))
            .Where(file => write.IsMatch(File.ReadAllText(file)))
            .Select(file => Path.GetFileName(file))
            .Order(StringComparer.Ordinal);

        Assert.Equal(owners, writers);
    }

    [GeneratedRegex(@"\.Jobs\.(Add|Update|Remove|Attach)|\.Jobs\b[^;]*\.Execute(Update|Delete)Async", RegexOptions.CultureInvariant)]
    private static partial Regex JobWrite();

    [GeneratedRegex(@"\b[jJ]ob\.(Admit|Start|Succeed|Fail|Cancel|Interrupt|Resume|EndNextStep)\(", RegexOptions.CultureInvariant)]
    private static partial Regex JobTransition();

    [GeneratedRegex(@"\.ActivityEvents\.(Add|Update|Remove|Attach)|\.ActivityEvents\b[^;]*\.Execute(Update|Delete)Async", RegexOptions.CultureInvariant)]
    private static partial Regex ActivityWrite();
}
