using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string DeliveryUrl(ProjectId project) => $"/api/projects/{project}/delivery-evidence";

    [Fact]
    public async Task Delivery_evidence_requires_owner_and_existing_project()
    {
        var project = await host.SeedProjectAsync();
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(DeliveryUrl(project.Id), Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(DeliveryUrl(new ProjectId(HexId.New())), Token)).StatusCode);
        var result = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project.Id), Token);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("runId").ValueKind);
        Assert.False(result.GetProperty("currentSource").GetBoolean());
        Assert.False(result.GetProperty("implementationComplete").GetBoolean());
        Assert.False(result.GetProperty("deliveryAllowed").GetBoolean());
        Assert.Equal("NOT_STARTED", Field(result.GetProperty("verification"), "stage"));
        Assert.Contains("NO_SOURCE_RUN", result.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
    }

    [Fact]
    public async Task Delivery_evidence_reports_current_source_but_does_not_accept_it()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var result = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
        Assert.Equal(run, Field(result, "runId"));
        Assert.True(result.GetProperty("currentSource").GetBoolean());
        Assert.True(result.GetProperty("implementationComplete").GetBoolean());
        Assert.True(Sha256Hex.IsValid(Field(result, "sourceSha256")));
        Assert.True(Sha256Hex.IsValid(Field(result, "lineageSha256")));
        Assert.Equal("index.html", Field(Assert.Single(result.GetProperty("artifacts").EnumerateArray()), "path"));
        Assert.Equal("SOURCE_GENERATED", Field(result.GetProperty("verification"), "stage"));
        Assert.Equal("NOT_VERIFIED", Field(result.GetProperty("verification"), "functionalStatus"));
        foreach (var flag in new[] { "engineeringComplete", "productAccepted", "deliveryAllowed", "verified", "executionEnabled" })
        {
            Assert.False(result.GetProperty(flag).GetBoolean());
        }

        Assert.Contains("INDEPENDENT_REVIEWS_REQUIRED", result.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        Assert.Contains("QUALIFIED_VERIFICATION_REQUIRED", result.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        var other = await host.SeedProjectAsync();
        var unrelated = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(other.Id), Token);
        Assert.Equal(JsonValueKind.Null, unrelated.GetProperty("runId").ValueKind);
        Assert.Empty(unrelated.GetProperty("artifacts").EnumerateArray());
    }

    [Fact]
    public async Task Delivery_does_not_erase_open_same_source_concerns_after_a_clean_replacement_review()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var earlier = await LeadWithFindingAsync(project, run, client);
        var later = await RunLeadAsync(project, run, client);
        Assert.NotEqual(earlier.Id, later.Id);
        _ = await RunQaAsync(project, run, client);
        var evidence = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
        Assert.Contains("UNRESOLVED_STATIC_ISSUES", evidence.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        Assert.Equal("STATIC_CONCERNS", Field(evidence.GetProperty("verification"), "staticReviewStatus"));
        Assert.False(evidence.GetProperty("verified").GetBoolean());
        Assert.False(evidence.GetProperty("deliveryAllowed").GetBoolean());
    }

    [Fact]
    public async Task Delivery_evidence_rechecks_lineage_instead_of_promoting_saved_source()
    {
        var (project, _, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var before = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
        Assert.True(before.GetProperty("currentSource").GetBoolean());
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ModelDigest, (string?)null), Token);
        }

        var after = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
        Assert.False(after.GetProperty("currentSource").GetBoolean());
        Assert.False(after.GetProperty("implementationComplete").GetBoolean());
        Assert.False(after.GetProperty("deliveryAllowed").GetBoolean());
        Assert.Equal("NOT_STARTED", Field(after.GetProperty("verification"), "stage"));
        Assert.Contains("SOURCE_LINEAGE_UNPROVEN", after.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
    }

    [Fact]
    public async Task Delivery_evidence_preserves_smoke_status_without_promoting_verification()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var store = host.Services.GetRequiredService<ISourceSmokeEvidenceStore>();
        var admission = Admission(scope);
        var receipt = (await store.ReserveAsync(project, run, admission, Token)).Receipt;
        var pending = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
        Assert.Contains("SOURCE_SMOKE_CLEANUP_PENDING", pending.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        await store.RecordAsync(project, receipt.Id, Observation(receipt, admission.Pins), Token);
        var result = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
        var smoke = Assert.Single(result.GetProperty("smoke").EnumerateArray());
        Assert.Equal(receipt.Id, Field(smoke, "id"));
        Assert.True(smoke.GetProperty("current").GetBoolean());
        Assert.Equal("SMOKE_PASS_NOT_VERIFIED", Field(smoke, "status"));
        Assert.False(result.GetProperty("deliveryAllowed").GetBoolean());
        Assert.Equal("SOURCE_GENERATED", Field(result.GetProperty("verification"), "stage"));
        Assert.DoesNotContain("SOURCE_SMOKE_CLEANUP_PENDING", result.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
    }
}
