using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatorySourceWriteTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Fact]
    public async Task Observatory_source_write_requires_exact_provenance_and_project_scope()
    {
        var (project, run, lease) = await SeedAsync();
        var (unprovenProject, _, unprovenLease) = await SeedAsync(proven: false);
        var path = $"/api/projects/{project}/observatory/source-writes/{lease}";
        using var disabled = host.CreateAuthenticatedClient();
        Assert.Equal(HttpStatusCode.NotFound, (await disabled.GetAsync(path, Token)).StatusCode);

        // The seed runs are finished before starting a second host on the fixture database.
        using var enabled = host.Alongside(builder =>
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", "true"));
        using var anonymous = enabled.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, Token)).StatusCode);
        using var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestHost.OwnerToken);

        var receipt = await client.GetFromJsonAsync<JsonElement>(path, Token);
        Assert.Equal(lease, Field(receipt, "leaseId"));
        Assert.Equal(run, Field(receipt, "runId"));
        Assert.Equal("PersistedNotVerified", Field(receipt, "status"));
        Assert.True(Sha256Hex.IsValid(Field(receipt, "beforeSourceSha256")));
        Assert.True(Sha256Hex.IsValid(Field(receipt, "afterSourceSha256")));
        Assert.False(receipt.TryGetProperty("content", out _));
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var write = await context.EngineeringSourceWrites.AsNoTracking().SingleAsync(w => w.LeaseId == lease, Token);
        Assert.Equal(write.Sequence, receipt.GetProperty("sequence").GetInt64());
        Assert.Equal(write.AfterSourceSha256, Field(receipt, "afterSourceSha256"));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
            $"/api/projects/{unprovenProject}/observatory/source-writes/{lease}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
            $"/api/projects/{unprovenProject}/observatory/source-writes/{unprovenLease}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
            $"/api/projects/{project}/observatory/source-writes/{HexId.New()}", Token)).StatusCode);
    }
}
