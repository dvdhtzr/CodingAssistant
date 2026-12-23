using System.Text.Json;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class WebTestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly string Hash = new('a', 64);

    private static WebTestCase Case(string id = "test-1", string text = "115.00") => new(id, "A bill of 100 is 115",
        new WebTestSource("requirement", "The page adds the tip"), [new("click", "Calculate"), new("expect", null, text)]);

    private static WebTestList Proposed(ProjectId project, params WebTestCase[] tests)
    {
        var list = WebTestList.Start(project, HexId.New(), Hash, Hash, "local:9b", null, Now);
        list.Propose(tests, Now);
        return list;
    }

    /// <summary>The script that carries out a list checks the same file, so both accept and refuse the same lists.</summary>
    [Fact]
    public void Lists_follow_the_contract_that_the_runner_shares()
    {
        using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "tests", "m4", "web_test_list_contract.json")));

        var good = contract.RootElement.GetProperty("good").EnumerateArray().ToArray();
        Assert.Equal(2, good.Length);
        Assert.All(good, item =>
        {
            var text = WebTestListRules.Canonical(WebTestListRules.Read(item.GetProperty("list").GetRawText()));
            Assert.Equal(item.GetProperty("sha256").GetString(), Sha256Hex.Of(text).Value);
        });
        var bad = contract.RootElement.GetProperty("bad").EnumerateArray().ToArray();
        Assert.Equal(20, bad.Length);
        Assert.All(bad, item => Assert.Equal(item.GetProperty("code").GetString(),
            Assert.Throws<WebTestListException>(() => WebTestListRules.Canonical(Flat(item.GetProperty("list")))).Code));
    }

    [Fact]
    public void The_owner_approves_exactly_what_was_shown_and_changed_tests_count_as_the_owners()
    {
        var project = ProjectId.New();
        var list = Proposed(project, Case(), Case("test-2"), Case("test-3"));
        var shown = list.TestsSha256!;

        Assert.Equal(ErrorCode.StaleRevision, Assert.Throws<DomainException>(() => list.Approve(Hash, list.Tests, Now)).Error);
        Assert.Equal(ErrorCode.InvalidInput, Assert.Throws<DomainException>(() => list.Approve(shown, [], Now)).Error);
        Assert.Equal(WebTestListStatus.Proposed, list.Status);

        list.Approve(shown, [Case() with { Source = new("bug-report", "Forged") }, Case("test-2", "120.00"), Case("mine")], Now);

        Assert.Equal(["requirement", "owner", "owner"], list.Tests.Select(t => t.Source.Kind));
        Assert.Equal("The page adds the tip", list.Tests[0].Source.Reference);
        Assert.Equal(shown, list.ProposedSha256);
        Assert.NotEqual(shown, list.TestsSha256);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<DomainException>(() => list.Approve(list.TestsSha256!, list.Tests, Now)).Error);
    }

    [Fact]
    public void A_run_needs_an_approved_list_for_the_same_plan()
    {
        var project = ProjectId.New();
        var scope = new SourceSmokeScopeBinding(project, HexId.New(), Hash, Hash, Hash, Hash, Hash, 1);
        var pins = new WebTestPins(Hash, Hash, Hash, "29.1.2", "digest");
        var list = Proposed(project, Case());

        Assert.Throws<DomainException>(() => WebTestRun.Start(scope, list, "sample:working", pins, Now));
        list.Approve(list.TestsSha256!, list.Tests, Now);
        Assert.Throws<DomainException>(() => WebTestRun.Start(scope with { PlanSha256 = new('b', 64) }, list, "sample:working", pins, Now));
        Assert.Throws<DomainException>(() => WebTestRun.Start(scope with { ProjectId = ProjectId.New() }, list, "sample:working", pins, Now));
        Assert.Equal(pins, WebTestRun.Start(scope, list, "sample:working", pins, Now).Pins);
    }

    [Theory]
    [InlineData("CHECKS_PASSED_NOT_VERIFIED", true, true, null, "CHECKS_PASSED_NOT_VERIFIED")]
    [InlineData("TESTS_FAILED", false, true, null, "TESTS_FAILED")]
    [InlineData("CHECKS_PASSED_NOT_VERIFIED", false, true, null, "VERIFICATION_BLOCKED")] // Claims more than its results show.
    [InlineData("TESTS_FAILED", true, true, null, "VERIFICATION_BLOCKED")]
    [InlineData("CHECKS_PASSED_NOT_VERIFIED", true, false, null, "VERIFICATION_BLOCKED")] // The container was not removed.
    [InlineData("CHECKS_PASSED_NOT_VERIFIED", true, true, "SIMPLE_WEB_RUN_CANCELLED", "VERIFICATION_BLOCKED")]
    [InlineData("BUILD_FAILED", true, true, null, "VERIFICATION_BLOCKED")]
    [InlineData("VERIFIED", true, true, null, "VERIFICATION_BLOCKED")]
    public void A_result_counts_only_when_it_fits_the_list_and_the_container_is_gone(string status, bool passed, bool removed, string? reason, string saved)
    {
        var project = ProjectId.New();
        var list = Proposed(project, Case());
        list.Approve(list.TestsSha256!, list.Tests, Now);
        var run = WebTestRun.Start(new SourceSmokeScopeBinding(project, HexId.New(), Hash, Hash, Hash, Hash, Hash, 1), list, "sample:working",
            new WebTestPins(Hash, Hash, Hash, "29.1.2", "digest"), Now);
        var report = new WebTestReport(status, [], [passed ? new("test-1", true, null, null, "") : new("test-1", false, 2, "TEXT_NOT_FOUND", "Total 85.00")],
            Hash, removed, !removed, reason);

        run.Record(report, list.Tests, Now);
        run.Record(report with { Status = "CHECKS_PASSED_NOT_VERIFIED" }, list.Tests, Now); // A saved result does not change.
        run.Interrupt(Now);

        Assert.Equal((WebTestRunState.Recorded, saved), (run.State, run.Status));
        Assert.Equal(saved == "VERIFICATION_BLOCKED", run.Report!.Results.Count == 0);
        if (saved == "TESTS_FAILED")
        {
            Assert.Equal(new WebTestStep("expect", null, "115.00"), run.Report.Results[0].FailedStep);
        }
    }

    private static WebTestCase[] Flat(JsonElement list) =>
        [.. list.GetProperty("tests").EnumerateArray().Select(t => new WebTestCase(t.GetProperty("id").GetString()!, t.GetProperty("title").GetString()!,
            new WebTestSource(t.GetProperty("source").GetProperty("kind").GetString()!, t.GetProperty("source").GetProperty("reference").GetString()!),
            [.. t.GetProperty("steps").EnumerateArray().Select(s => WebTestListRules.Shape(s.GetProperty("action").GetString()!,
                Part(s, "page", "field", "name", "key", "near"), Part(s, "text", "option")))]))];

    private static string? Part(JsonElement step, params string[] names) =>
        names.Select(n => step.TryGetProperty(n, out var value) ? value.GetString() : null).FirstOrDefault(v => v is not null);

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "CodingAssistant.slnx")))
        {
            folder = folder.Parent;
        }

        return folder.FullName;
    }
}
