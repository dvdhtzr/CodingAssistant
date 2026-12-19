using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class WorkPlanEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A project with an approved plan; returns its URL and plan hash.</summary>
    private async Task<(HttpClient Client, string Url, string PlanSha)> PlannedAsync()
    {
        var (client, url, version, sha) = await ApprovedAsync(host);
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var plan = await PlanAsync(client, url, version, sha);
        return (client, url, plan.GetProperty("planSha256").GetString()!);
    }

    /// <summary>Proposes and approves a delegation for the given operations; returns the approved policy hash.</summary>
    private static async Task<string> ApproveDelegationAsync(HttpClient client, string url, string planSha, params string[] operations)
    {
        var proposed = await Json(await client.PostAsJsonAsync(url + "/engineering-delegation/propose",
            new { expectedRevision = 0, planSha256 = planSha, operations }, Token));
        var hash = proposed.GetProperty("policySha256").GetString()!;
        await Json(await client.PostAsJsonAsync(url + "/engineering-delegation/approve",
            new { revision = 1, policySha256 = hash, confirmation = "APPROVE " + hash }, Token));
        return hash;
    }

    private static string SetPriorityReply(int baseRevision, string packageId) =>
        "{\"baseRevision\":" + baseRevision + ",\"rationale\":\"Run this package first.\",\"operations\":[" +
        "{\"kind\":\"SetPriority\",\"packageId\":\"" + packageId + "\",\"priority\":1}]}";

    private static string FirstPackageId(JsonElement graph) =>
        graph.GetProperty("packages").EnumerateArray().First().GetProperty("id").GetString()!;

    private static async Task RefusedWith(HttpResponseMessage response, string code)
    {
        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(code, await ProjectEndpointTests.ErrorOf(response));
    }

    private const string Proposals = "/work-plan/proposals";

    private static object Proposal(JsonElement graph, string policySha) => new
    {
        policyRevision = 1,
        policySha256 = policySha,
        expectedSourceSha256 = graph.GetProperty("sourceSha256").GetString(),
        expectedPlanSha256 = graph.GetProperty("planSha256").GetString(),
    };

    [Fact]
    public async Task Technical_lead_proposal_without_a_schedule_work_delegation_is_refused_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "SendMessage");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        host.Chat.TechnicalLeadReorganizationReply = SetPriorityReply(0, FirstPackageId(before));
        try
        {
            await RefusedWith(await client.PostAsJsonAsync(url + Proposals, Proposal(before, policy), Token), "DELEGATION_NOT_AUTHORIZED");
        }
        finally
        {
            host.Chat.TechnicalLeadReorganizationReply = null;
        }

        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Technical_lead_proposal_is_applied_as_one_revision_and_read_back()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        host.Chat.TechnicalLeadReorganizationReply = SetPriorityReply(0, FirstPackageId(before));
        try
        {
            var result = await Json(await client.PostAsJsonAsync(url + Proposals, Proposal(before, policy), Token));

            Assert.Equal(1, result.GetProperty("revision").GetInt32());
            var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
            Assert.Equal(1, after.GetProperty("revision").GetInt32());
        }
        finally
        {
            host.Chat.TechnicalLeadReorganizationReply = null;
        }
    }

    [Fact]
    public async Task Technical_lead_reply_that_stays_malformed_is_refused_as_model_output_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        host.Chat.TechnicalLeadReorganizationReply = "not json";
        try
        {
            await RefusedWith(await client.PostAsJsonAsync(url + Proposals, Proposal(before, policy), Token), "MODEL_OUTPUT_REJECTED");
        }
        finally
        {
            host.Chat.TechnicalLeadReorganizationReply = null;
        }

        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    /// <summary>Runs one proposal with the scripted Technical Lead reply and clears the script afterwards.</summary>
    private async Task<HttpResponseMessage> ProposeWithReplyAsync(HttpClient client, string url, object body, string reply)
    {
        host.Chat.TechnicalLeadReorganizationReply = reply;
        try
        {
            return await client.PostAsJsonAsync(url + Proposals, body, Token);
        }
        finally
        {
            host.Chat.TechnicalLeadReorganizationReply = null;
        }
    }

    [Fact]
    public async Task Caller_supplied_reorganization_route_does_not_exist_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        var response = await client.PostAsJsonAsync(url + "/work-plan/reorganizations", new
        {
            replyJson = SetPriorityReply(0, FirstPackageId(before)),
            policyRevision = 1,
            policySha256 = policy,
            expectedSourceSha256 = before.GetProperty("sourceSha256").GetString(),
            expectedPlanSha256 = before.GetProperty("planSha256").GetString(),
        }, Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Technical_lead_proposal_is_recorded_in_activity()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        await Json(await ProposeWithReplyAsync(client, url, Proposal(before, policy), SetPriorityReply(0, FirstPackageId(before))));

        var activity = await client.GetFromJsonAsync<JsonElement>(url + "/activity", Token);
        Assert.Contains("WorkPlanRevised", activity.GetProperty("events").EnumerateArray()
            .Select(e => e.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task Technical_lead_proposal_at_a_stale_base_revision_is_refused_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        var response = await ProposeWithReplyAsync(client, url, Proposal(before, policy), SetPriorityReply(7, FirstPackageId(before)));

        await RefusedWith(response, "STALE_REVISION");
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Technical_lead_proposal_for_a_source_that_changed_is_refused_before_the_model_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        var body = new
        {
            policyRevision = 1,
            policySha256 = policy,
            expectedSourceSha256 = new string('0', 64),
            expectedPlanSha256 = before.GetProperty("planSha256").GetString(),
        };

        var response = await ProposeWithReplyAsync(client, url, body, SetPriorityReply(0, FirstPackageId(before)));

        await RefusedWith(response, "SOURCE_CHANGED");
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    private static JsonElement[] RevisedEvents(JsonElement activity) =>
        [.. activity.GetProperty("events").EnumerateArray().Where(e => e.GetProperty("kind").GetString() == "WorkPlanRevised")];

    [Fact]
    public async Task Technical_lead_proposal_runs_on_the_projects_chosen_technical_lead_model()
    {
        var (client, url, planSha) = await PlannedAsync();
        await Json(await client.PutAsJsonAsync(url + "/agent-models/TechnicalLead", new { model = "small:3b" }, Token));
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        await Json(await ProposeWithReplyAsync(client, url, Proposal(before, policy), SetPriorityReply(0, FirstPackageId(before))));

        var activity = await client.GetFromJsonAsync<JsonElement>(url + "/activity", Token);
        var revised = Assert.Single(RevisedEvents(activity));
        Assert.Equal("small:3b", revised.GetProperty("model").GetString());
        Assert.Equal("TechnicalLead", revised.GetProperty("actor").GetString());
    }

    [Fact]
    public async Task Technical_lead_proposal_with_an_uninstalled_technical_lead_model_is_refused_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var project = new ProjectId(url.Split('/')[^1]);
        // The owner endpoint refuses an uninstalled choice, so store one directly, as if the model was removed later.
        await host.Services.GetRequiredService<IRoleModelStore>().SetAsync(
            AgentRoleModel.Choose(project, AgentRole.TechnicalLead, "absent:7b", DateTimeOffset.UtcNow), Token);
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        var response = await ProposeWithReplyAsync(client, url, Proposal(before, policy), SetPriorityReply(0, FirstPackageId(before)));

        await Refused(response, HttpStatusCode.ServiceUnavailable, "MODEL_NOT_INSTALLED");
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
        Assert.Empty(RevisedEvents(await client.GetFromJsonAsync<JsonElement>(url + "/activity", Token)));
    }

    [Fact]
    public async Task Anonymous_requests_to_the_work_plan_are_refused()
    {
        var (_, url, planSha) = await PlannedAsync();
        using var anonymous = host.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url + "/work-plan", Token)).StatusCode);
        var body = new { policyRevision = 1, policySha256 = planSha, expectedSourceSha256 = planSha, expectedPlanSha256 = planSha };
        var post = await anonymous.PostAsJsonAsync(url + Proposals, body, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
    }

    [Fact]
    public async Task Work_plan_of_a_project_that_does_not_exist_is_not_found()
    {
        using var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{new ProjectId(HexId.New())}";

        await Refused(await client.GetAsync(url + "/work-plan", Token), HttpStatusCode.NotFound, "NOT_FOUND");
        await Refused(await client.PostAsJsonAsync(url + Proposals,
            new { policyRevision = 1, policySha256 = "", expectedSourceSha256 = "", expectedPlanSha256 = "" },
            Token), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Malformed_project_id_is_refused_as_invalid_input()
    {
        using var client = host.CreateAuthenticatedClient();

        await Refused(await client.GetAsync("/api/projects/not-a-project/work-plan", Token),
            HttpStatusCode.BadRequest, "INVALID_ID");
        await Refused(await client.PostAsJsonAsync("/api/projects/not-a-project" + Proposals,
            new { policyRevision = 1, policySha256 = "", expectedSourceSha256 = "", expectedPlanSha256 = "" },
            Token), HttpStatusCode.BadRequest, "INVALID_ID");
    }
}
