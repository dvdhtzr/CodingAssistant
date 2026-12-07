using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task Atlas_review_overlay_and_repair_progress_are_exact_run_owner_readbacks_not_authority()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var review = await LeadWithFindingAsync(project, run, client);
        var root = $"/api/projects/{project}/engineering-runs/{run}";
        var atlas = await client.GetFromJsonAsync<JsonElement>(root + "/atlas/evidence", Token);
        Assert.Equal(run, Field(atlas, "runId"));
        Assert.Equal(run, Field(atlas.GetProperty("graph"), "runId"));
        Assert.True(atlas.GetProperty("currentSource").GetBoolean());
        Assert.Equal("NOT_TESTED", Field(atlas, "verificationStatus"));
        Assert.False(atlas.GetProperty("verified").GetBoolean());
        var issue = Assert.Single(atlas.GetProperty("issues").GetProperty("issues").EnumerateArray()).GetProperty("issue");
        Assert.Equal("index.html", Field(issue.GetProperty("finding"), "path"));
        Assert.Equal(review.Id, Field(Assert.Single(issue.GetProperty("references").EnumerateArray()), "reviewId"));
        Assert.Contains(atlas.GetProperty("graph").GetProperty("nodes").EnumerateArray(),
            node => Field(node, "kind") == "File" && Field(node, "path") == "index.html");
        var progress = await client.GetFromJsonAsync<JsonElement>(root + "/repair-progress", Token);
        Assert.Empty(progress.GetProperty("attempts").EnumerateArray());
        Assert.False(progress.GetProperty("sourceWriteAuthorized").GetBoolean());

        using var anonymous = host.CreateClient();
        var other = await host.SeedProjectAsync();
        foreach (var suffix in new[] { "/atlas/evidence", "/repair-progress" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(root + suffix, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
                $"/api/projects/{other.Id}/engineering-runs/{run}" + suffix, Token)).StatusCode);
        }

        var authorizationUrl = $"/api/projects/{project}/upfront-team-authorization";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(authorizationUrl, Token)).StatusCode);
        var team = await client.GetFromJsonAsync<JsonElement>(authorizationUrl, Token);
        var authorization = team.GetProperty("authorization");
        Assert.Empty(authorization.GetProperty("authorizations").EnumerateArray());
        Assert.False(authorization.GetProperty("combinedPlanAndRepairApproval").GetBoolean());
        Assert.False(authorization.GetProperty("sourceWriteAuthorized").GetBoolean());

        await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await db.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ModelDigest, (string?)null), Token);
        }

        var damaged = await client.GetFromJsonAsync<JsonElement>(root + "/atlas/evidence", Token);
        Assert.False(damaged.GetProperty("currentSource").GetBoolean());
        Assert.Equal(JsonValueKind.Null, damaged.GetProperty("lineageSha256").ValueKind);
        Assert.False(damaged.GetProperty("verified").GetBoolean());
    }
}
