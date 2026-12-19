using System.Net;
using System.Net.Http.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // Independently authored expected sequences, not copied from the actual projection at runtime.
    private static readonly BehavioralAssertionOperation[][] ExpectedAssertionOperations =
    [
        [Op("RequireDisplayEquals", "0"), Op("ClickExactButton", "2"), Op("ClickExactButton", "Add"),
            Op("ClickExactButton", "3"), Op("ClickExactButton", "Equals"), Op("RequireDisplayEquals", "5")],
        [Op("RequireDisplayEquals", "0"), Op("KeyboardType", "12.5/2"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "6.25")],
        [Op("RequireDisplayEquals", "0"), Op("KeyboardType", "0.1+0.2"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "0.3")],
        [Op("KeyboardType", "19"), Op("KeyboardPress", "Backspace"), Op("RequireDisplayEquals", "1"),
            Op("KeyboardType", "2"), Op("RequireDisplayEquals", "12"), Op("ClickExactButton", "Clear"),
            Op("KeyboardType", "9/0"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "Cannot divide by zero"),
            Op("ClickExactButton", "Clear"), Op("RequireDisplayEquals", "0"),
            Op("KeyboardType", "6/2"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "3")],
        [Op("KeyboardType", "8+2"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "10"),
            Op("ClickExactButton", "Clear"), Op("ClickExactButton", "Back recall"), Op("RequireDisplayEquals", "10"),
            Op("ClickExactButton", "Clear"), Op("KeyboardType", "7*3"), Op("KeyboardPress", "Enter"),
            Op("RequireDisplayEquals", "21"), Op("ClickExactButton", "History"), Op("RequireHistoryItemCountEquals", "2"),
            Op("ClickExactHistoryButton", "8 + 2 = 10"), Op("RequireDisplayEquals", "10")],
        [Op("KeyboardType", "2+3"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "5"), Op("ReloadPage", ""),
            Op("ClickExactButton", "History"), Op("RequireHistoryItemCountEquals", "1"),
            Op("ClickExactHistoryButton", "2 + 3 = 5"), Op("RequireDisplayEquals", "5")],
        [Op("KeyboardType", "2+3"), Op("KeyboardPress", "Enter"), Op("RequireDisplayEquals", "5"),
            Op("RequireRestartFunction", "function", "s"), Op("InvokeTrustedRestart", "reopened", "s"),
            Op("ClickExactButton", "History", "reopened"), Op("RequireHistoryItemCountEquals", "1", "reopened"),
            Op("ClickExactHistoryButton", "2 + 3 = 5", "reopened"), Op("RequireDisplayEquals", "5", "reopened")],
    ];

    private static BehavioralAssertionOperation Op(string kind, string value, string target = "p") => new(kind, target, value);

    [Fact]
    public async Task Production_assertion_projection_pins_every_operation_and_driver_requirement()
    {
        var (_, _, input, _) = await CoverageFixtureAsync();
        var projector = host.Services.GetRequiredService<IBehavioralAssertionProjector>();
        var projection = projector.Project(input.EvaluatorSource);
        Assert.Equal(input.EvaluatorSha256, projection.EvaluatorSha256);
        Assert.Equal(EvaluationCases, projection.Cases.Select(c => c.Name));
        Assert.Equal(projection.ProjectionSha256, projector.Project(input.EvaluatorSource).ProjectionSha256);
        Assert.True(Sha256Hex.IsValid(projection.ProjectionSha256));
        for (var i = 0; i < projection.Cases.Count; i++)
        {
            var actual = projection.Cases[i];
            Assert.Equal(ExpectedAssertionOperations[i], actual.Steps.Select(s => s.Operation));
            Assert.All(actual.Steps, step => Assert.InRange(step.SourceLine, actual.StartLine + 1, actual.EndLine - 1));
            Assert.Equal(i == 6 ? new[] { "FreshIsolatedSession", "NewBrowserProcessSamePrivateProfile" } :
                new[] { "FreshIsolatedSession" }, actual.DriverRequirements);
        }

        foreach (var changed in new[]
        {
            input.EvaluatorSource.Replace("count(p)!==2", "count(p)!==3", StringComparison.Ordinal),
            input.EvaluatorSource.Replace("await click(p,'Clear');await click(p,'Back recall');",
                "await click(p,'Back recall');await click(p,'Clear');", StringComparison.Ordinal),
            input.EvaluatorSource.Replace("output#display", "button#display", StringComparison.Ordinal),
            input.EvaluatorSource.Replace("await page.keyboard.press('Enter');", "", StringComparison.Ordinal),
            input.EvaluatorSource + "\n",
        })
        {
            Assert.NotEqual(input.EvaluatorSource, changed);
            Assert.Throws<DomainException>(() => projector.Project(changed));
        }
    }

    [Fact]
    public async Task Typed_coverage_preview_is_exact_project_scoped_read_only_and_never_authorizes()
    {
        var (project, run, _, request) = await CoverageFixtureAsync();
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        var url = $"/api/projects/{project}/behavioral-coverage/preview";
        async Task<BehavioralCoveragePreview> PreviewAsync(BehavioralCoveragePreviewRequest candidate)
        {
            using var response = await client.PostAsJsonAsync(url, candidate, Token);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<BehavioralCoveragePreview>(Token))!;
        }

        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var beforeJobs = await db.Jobs.CountAsync(Token);
        var beforeEvents = await db.ActivityEvents.CountAsync(Token);
        var beforeLeases = await db.InferenceLeases.CountAsync(Token);
        var exact = await PreviewAsync(request);
        Assert.Equal(project.Value, exact.ProjectId);
        Assert.Equal(run, exact.RunId);
        Assert.True(exact.StaticSequencesMatch);
        Assert.True(Sha256Hex.IsValid(exact.PreviewSha256));
        Assert.Equal(exact.PreviewSha256, (await PreviewAsync(request)).PreviewSha256);
        Assert.True(Sha256Hex.IsValid(exact.PlanSha256));
        Assert.True(Sha256Hex.IsValid(exact.SpecificationSha256));
        Assert.True(Sha256Hex.IsValid(exact.ArchitectureSha256));
        Assert.False(exact.MappingApproved);
        Assert.False(exact.DriverQualified);
        Assert.False(exact.CoverageAuthorized);
        Assert.False(exact.ExecutionEnabled);
        Assert.False(exact.RuntimeQualified);
        Assert.False(exact.ProductAccepted);
        Assert.Contains("NewBrowserProcessSamePrivateProfile", exact.Criteria.Single(c => c.CriterionId == "history:3").Cases[0].DriverRequirements);

        var obligations = request.Obligations!.ToArray();
        var history = obligations[4];
        var original = history.Cases![0];
        var operations = original.Operations!.ToArray();
        operations[11] = Op("RequireHistoryItemCountEquals", "3");
        obligations[4] = history with { Cases = [original with { Operations = operations }] };
        var changed = await PreviewAsync(request with { Obligations = obligations });
        Assert.False(changed.StaticSequencesMatch);
        Assert.False(changed.CoverageAuthorized);
        Assert.NotEqual(exact.PreviewSha256, changed.PreviewSha256);
        Assert.Equal("SequenceMismatch", changed.Criteria.Single(c => c.CriterionId == "history:1").Cases[0].Status);

        Assert.Equal(operations, changed.Criteria.Single(c => c.CriterionId == "history:1").Cases[0].ProposedOperations);
        var wrongTarget = original.Operations!.ToArray();
        wrongTarget[5] = Op("ClickExactButton", "10");
        obligations[4] = history with { Cases = [original with { Operations = wrongTarget }] };
        Assert.False((await PreviewAsync(request with { Obligations = obligations })).StaticSequencesMatch);
        var reordered = original.Operations!.ToArray();
        (reordered[3], reordered[4]) = (reordered[4], reordered[3]);
        obligations[4] = history with { Cases = [original with { Operations = reordered }] };
        Assert.False((await PreviewAsync(request with { Obligations = obligations })).StaticSequencesMatch);

        obligations[4] = history with { Cases = [original with { Operations = null }] };
        var missing = await PreviewAsync(request with { Obligations = obligations });
        Assert.False(missing.StaticSequencesMatch);
        Assert.Equal("UnsupportedOrMissing", missing.Criteria.Single(c => c.CriterionId == "history:1").Cases[0].Status);
        using var partial = await client.PostAsJsonAsync(url, request with { Obligations = obligations.Take(6).ToArray() }, Token);
        Assert.Equal(HttpStatusCode.Conflict, partial.StatusCode);
        using var stale = await client.PostAsJsonAsync(url,
            request with { Review = request.Review! with { SourceSha256 = new string('a', 64) } }, Token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var unauthenticated = await anonymous.PostAsJsonAsync(url, request, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.Equal(beforeJobs, await db.Jobs.CountAsync(Token));
        Assert.Equal(beforeEvents, await db.ActivityEvents.CountAsync(Token));
        Assert.Equal(beforeLeases, await db.InferenceLeases.CountAsync(Token));
        var other = await host.SeedProjectAsync();
        using var crossProject = await client.PostAsJsonAsync($"/api/projects/{other.Id}/behavioral-coverage/preview", request, Token);
        Assert.Equal(HttpStatusCode.NotFound, crossProject.StatusCode);
    }

    [Fact]
    public async Task Even_exact_sequences_cannot_approve_an_unrelated_prose_requirement()
    {
        var (project, run, _) = await SeedAsync(outline: UncoveredCalculatorOutline);
        var source = await ReadSourceAsync(project, run);
        var review = new BehavioralReviewRequest(run, source.State.SourceFingerprint(), source.LineageSha256,
            [new("export:1", EvaluationCases)]);
        var obligations = EvaluationCases.Select((name, i) =>
            new BehavioralCaseObligations(name, ExpectedAssertionOperations[i])).ToArray();
        var service = host.Services.GetRequiredService<BehavioralCoveragePreviewService>();
        var preview = await service.PreviewAsync(project, new(review, [new("export:1", obligations)]), Token);
        Assert.True(preview.StaticSequencesMatch);
        Assert.Contains("CSV", Assert.Single(preview.Criteria).CriterionText, StringComparison.Ordinal);
        Assert.False(preview.MappingApproved);
        Assert.False(preview.CoverageAuthorized);

        var unsupported = await service.PreviewAsync(project,
            new(review, [new("export:1", EvaluationCases.Select(name => new BehavioralCaseObligations(name, null)).ToArray())]), Token);
        Assert.False(unsupported.StaticSequencesMatch);
        Assert.All(Assert.Single(unsupported.Criteria).Cases, c => Assert.Equal("UnsupportedOrMissing", c.Status));
        Assert.False(unsupported.CoverageAuthorized);
    }

    private async Task<(ProjectId Project, string Run, BehavioralContractInput Input, BehavioralCoveragePreviewRequest Request)> CoverageFixtureAsync()
    {
        var (project, run, _) = await SeedAsync(outline: QualifiedCalculatorOutline);
        var source = await ReadSourceAsync(project, run);
        var mappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var review = new BehavioralReviewRequest(run, source.State.SourceFingerprint(), source.LineageSha256, mappings);
        var input = host.Services.GetRequiredService<IBehavioralContractInspector>().Capture(source, review);
        var obligations = mappings.Select((m, i) =>
            new BehavioralCriterionObligations(m.CriterionId, [new(m.Cases[0], ExpectedAssertionOperations[i])])).ToArray();
        return (project, run, input, new(review, obligations));
    }
}
