using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class ObservatoryHistoryTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task History_reads_old_invocations_without_mixing_projects_or_moving_watermark()
    {
        var project = await host.SeedProjectAsync();
        var other = await host.SeedProjectAsync();
        var old = HexId.New();
        var recent = HexId.New();
        var writer = host.Services.GetRequiredService<IActivityWriter>();
        Task AddAsync(ProjectId id, string invocation) => writer.AppendAsync(ActivityEvent.Create(id,
            "ObservatoryInvocationObserved", DateTimeOffset.UtcNow, new ActivityDetails(ActivityActor.SoftwareEngineer,
                ReferenceType: "ObservatoryInvocation", ReferenceId: invocation,
                PayloadJson: """{"schemaVersion":1,"stage":"RoundStarted","round":1,"attempt":1,"leaseId":null,"hostMessageCount":7}""")), Token);
        await AddAsync(project.Id, old);
        await AddAsync(project.Id, recent);
        await AddAsync(project.Id, old);
        await AddAsync(project.Id, recent);
        await AddAsync(other.Id, old);
        var path = $"/api/projects/{project.Id}/observatory/invocations";
        using var disabled = host.CreateAuthenticatedClient();
        Assert.Equal(HttpStatusCode.NotFound, (await disabled.GetAsync(path, Token)).StatusCode);

        using var enabled = host.WithWebHostBuilder(builder =>
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", "true"));
        using var anonymous = enabled.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, Token)).StatusCode);
        using var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestHost.OwnerToken);

        var first = await client.GetFromJsonAsync<JsonElement>(path + "?limit=1", Token);
        var watermark = first.GetProperty("watermark").GetInt64();
        var before = first.GetProperty("nextBefore").GetInt64();
        Assert.Equal(recent, first.GetProperty("invocations")[0].GetProperty("invocationId").GetString());
        await AddAsync(project.Id, old);
        var second = await client.GetFromJsonAsync<JsonElement>($"{path}?limit=1&watermark={watermark}&before={before}", Token);
        var entry = second.GetProperty("invocations")[0];
        Assert.Equal(old, entry.GetProperty("invocationId").GetString());
        Assert.Equal(2, entry.GetProperty("observationCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextBefore").ValueKind);

        var prefix = await client.GetFromJsonAsync<JsonElement>($"{path}?prefix={old}&watermark={watermark}", Token);
        Assert.Single(prefix.GetProperty("invocations").EnumerateArray());
        var detail = await client.GetFromJsonAsync<JsonElement>($"{path}/{old}?watermark={watermark}&limit=1", Token);
        var after = detail.GetProperty("nextAfter").GetInt64();
        Assert.Equal(old, detail.GetProperty("events")[0].GetProperty("referenceId").GetString());
        var next = await client.GetFromJsonAsync<JsonElement>($"{path}/{old}?watermark={watermark}&after={after}", Token);
        Assert.Single(next.GetProperty("events").EnumerateArray());
        Assert.True(next.GetProperty("events")[0].GetProperty("sequence").GetInt64() > after);
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextAfter").ValueKind);

        var isolated = await client.GetFromJsonAsync<JsonElement>(
            $"/api/projects/{other.Id}/observatory/invocations/{recent}?watermark={watermark}", Token);
        Assert.Empty(isolated.GetProperty("events").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?limit=51", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?prefix=invalid", Token)).StatusCode);
    }
}
