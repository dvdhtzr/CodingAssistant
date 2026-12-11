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
    public async Task Adjacent_observation_pair_preserves_order_and_refuses_cross_project_rows()
    {
        var project = await host.SeedProjectAsync();
        var other = await host.SeedProjectAsync();
        var invocation = HexId.New();
        var writer = Assert.IsAssignableFrom<IObservatoryObservationPairWriter>(
            host.Services.GetRequiredService<IActivityWriter>());
        var reader = host.Services.GetRequiredService<IActivityReader>();
        ActivityEvent Row(ProjectId id, string stage) => ActivityEvent.Create(id,
            "ObservatoryInvocationObserved", DateTimeOffset.UtcNow,
            new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "ObservatoryInvocation",
                ReferenceId: invocation, PayloadJson: JsonSerializer.Serialize(new { stage })));
        var first = Row(project.Id, "InvocationStarted");
        var second = Row(project.Id, "RoundStarted");
        await writer.AppendPairAsync(first, second, Token);
        Assert.True(first.Sequence > 0);
        Assert.Equal(first.Sequence + 1, second.Sequence);
        var rows = await reader.ReadKindsAsync(project.Id, ["ObservatoryInvocationObserved"], 100, Token);
        Assert.Equal(new[] { first.Sequence, second.Sequence }, rows.Select(row => row.Sequence));
        Assert.Equal(new[] { first.PayloadJson, second.PayloadJson }, rows.Select(row => row.PayloadJson));

        var rejected = Row(project.Id, "ValidationRejected");
        var mismatched = Row(other.Id, "CorrectionAppended");
        await Assert.ThrowsAsync<ArgumentException>(() => writer.AppendPairAsync(rejected, mismatched, Token));
        Assert.Equal(0, rejected.Sequence);
        Assert.Equal(0, mismatched.Sequence);
        Assert.Equal(2, (await reader.ReadKindsAsync(project.Id, ["ObservatoryInvocationObserved"], 100, Token)).Count);
        Assert.Empty(await reader.ReadKindsAsync(other.Id, ["ObservatoryInvocationObserved"], 100, Token));
    }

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

    [Fact]
    public async Task Ao4_history_includes_all_six_roles_without_expanding_protected_reader()
    {
        using var enabled = new TestHost { ObservatoryEnabled = true, RoleObservationEnabled = true };
        var project = await enabled.SeedProjectAsync();
        var other = await enabled.SeedProjectAsync();
        var writer = enabled.Services.GetRequiredService<IActivityWriter>();
        var scoped = enabled.Services.GetRequiredService<IObservatoryHistoryReader>();
        var actors = new[]
        {
            ActivityActor.ProductOwner, ActivityActor.SolutionArchitect, ActivityActor.TechnicalLead,
            ActivityActor.SoftwareEngineer, ActivityActor.LeadSoftwareEngineer, ActivityActor.QaEngineer,
        };
        var identities = new Dictionary<ActivityActor, string>();
        async Task AddAsync(ProjectId id, ActivityActor actor, string invocation, ActivityOrigin origin = ActivityOrigin.HostObservation)
        {
            await writer.AppendAsync(ActivityEvent.Create(id, "ObservatoryInvocationObserved", DateTimeOffset.UtcNow,
                new ActivityDetails(actor, ReferenceType: "ObservatoryInvocation", ReferenceId: invocation, Origin: origin,
                    PayloadJson: """{"schemaVersion":1,"stage":"RoundStarted","round":1,"attempt":1,"leaseId":null,"hostMessageCount":7}""")), Token);
        }

        foreach (var actor in actors)
        {
            var invocation = HexId.New();
            identities.Add(actor, invocation);
            await AddAsync(project.Id, actor, invocation);
        }

        await AddAsync(project.Id, ActivityActor.Host, HexId.New());
        await AddAsync(project.Id, ActivityActor.HumanOwner, HexId.New());
        await AddAsync(project.Id, ActivityActor.QaEngineer, HexId.New(), ActivityOrigin.AgentProposal);
        await AddAsync(other.Id, ActivityActor.QaEngineer, identities[ActivityActor.QaEngineer]);

        var path = $"/api/projects/{project.Id}/observatory/invocations";
        using var client = enabled.CreateAuthenticatedClient();
        var list = await client.GetFromJsonAsync<JsonElement>(path, Token);
        var watermark = list.GetProperty("watermark").GetInt64();
        var ids = list.GetProperty("invocations").EnumerateArray()
            .Select(item => item.GetProperty("invocationId").GetString()!).Order(StringComparer.Ordinal);
        Assert.Equal(identities.Values.Order(StringComparer.Ordinal), ids);

        foreach (var (actor, invocation) in identities)
        {
            var detail = await client.GetFromJsonAsync<JsonElement>($"{path}/{invocation}?watermark={watermark}", Token);
            var row = Assert.Single(detail.GetProperty("events").EnumerateArray());
            Assert.Equal(actor.ToString(), row.GetProperty("actor").GetString());
            Assert.Equal(invocation, row.GetProperty("referenceId").GetString());
            var protectedRows = await scoped.ReadAsync(project.Id, invocation, watermark, 0, 200, Token);
            Assert.Equal(actor == ActivityActor.SoftwareEngineer ? 1 : 0, protectedRows.Count);
        }

        var original = await scoped.ListAsync(project.Id, null, watermark, null, 50, Token);
        Assert.Equal(identities[ActivityActor.SoftwareEngineer], Assert.Single(original.Invocations).InvocationId);
        var foreign = await client.GetFromJsonAsync<JsonElement>(
            $"/api/projects/{other.Id}/observatory/invocations/{identities[ActivityActor.TechnicalLead]}?watermark={watermark}", Token);
        Assert.Empty(foreign.GetProperty("events").EnumerateArray());
        using var anonymous = enabled.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, Token)).StatusCode);
    }
}
