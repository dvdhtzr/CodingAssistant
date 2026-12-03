using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class WorkPlanEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string Reorganizations = "/work-plan/reorganizations";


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

    private static object Request(JsonElement graph, string policySha, string reply, string? sourceSha = null) => new
    {
        replyJson = reply,
        policyRevision = 1,
        policySha256 = policySha,
        expectedSourceSha256 = sourceSha ?? graph.GetProperty("sourceSha256").GetString(),
        expectedPlanSha256 = graph.GetProperty("planSha256").GetString(),
    };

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

    [Fact]
    public async Task Authorized_reorganization_is_appended_read_back_and_recorded_in_activity()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        var result = await Json(await client.PostAsJsonAsync(url + Reorganizations,
            Request(before, policy, SetPriorityReply(0, FirstPackageId(before))), Token));
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        var activity = await client.GetFromJsonAsync<JsonElement>(url + "/activity", Token);

        Assert.Equal(1, result.GetProperty("revision").GetInt32());
        Assert.Equal(1, after.GetProperty("revision").GetInt32());
        Assert.Contains("WorkPlanRevised", activity.GetProperty("events").EnumerateArray()
            .Select(e => e.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task Reorganization_without_a_schedule_work_delegation_is_refused_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "SendMessage");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        var response = await client.PostAsJsonAsync(url + Reorganizations,
            Request(before, policy, SetPriorityReply(0, FirstPackageId(before))), Token);

        await RefusedWith(response, "DELEGATION_NOT_AUTHORIZED");
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Malformed_reply_is_refused_as_model_output_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        var response = await client.PostAsJsonAsync(url + Reorganizations,
            Request(before, policy, "{\"baseRevision\":0,\"operations\":[{\"kind\":\"Suspend\""), Token);

        await RefusedWith(response, "MODEL_OUTPUT_REJECTED");
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Stale_base_revision_is_refused_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        var response = await client.PostAsJsonAsync(url + Reorganizations,
            Request(before, policy, SetPriorityReply(7, FirstPackageId(before))), Token);

        await RefusedWith(response, "STALE_REVISION");
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Source_that_changed_since_the_binding_is_refused_and_writes_nothing()
    {
        var (client, url, planSha) = await PlannedAsync();
        var policy = await ApproveDelegationAsync(client, url, planSha, "ScheduleWork");
        var before = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);

        var response = await client.PostAsJsonAsync(url + Reorganizations,
            Request(before, policy, SetPriorityReply(0, FirstPackageId(before)), sourceSha: new string('0', 64)), Token);

        await RefusedWith(response, "SOURCE_CHANGED");
        var after = await client.GetFromJsonAsync<JsonElement>(url + "/work-plan", Token);
        Assert.Equal(0, after.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Anonymous_requests_to_the_work_plan_are_refused()
    {
        var (_, url, planSha) = await PlannedAsync();
        using var anonymous = host.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url + "/work-plan", Token)).StatusCode);
        var body = new { replyJson = "{}", policyRevision = 1, policySha256 = planSha, expectedSourceSha256 = planSha, expectedPlanSha256 = planSha };
        var post = await anonymous.PostAsJsonAsync(url + Reorganizations, body, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
    }

    [Fact]
    public async Task Work_plan_of_a_project_that_does_not_exist_is_not_found()
    {
        using var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{new ProjectId(HexId.New())}";

        await Refused(await client.GetAsync(url + "/work-plan", Token), HttpStatusCode.NotFound, "NOT_FOUND");
        await Refused(await client.PostAsJsonAsync(url + Reorganizations,
            new { replyJson = "{}", policyRevision = 1, policySha256 = "", expectedSourceSha256 = "", expectedPlanSha256 = "" },
            Token), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Malformed_project_id_is_refused_as_invalid_input()
    {
        using var client = host.CreateAuthenticatedClient();

        await Refused(await client.GetAsync("/api/projects/not-a-project/work-plan", Token),
            HttpStatusCode.BadRequest, "INVALID_ID");
        await Refused(await client.PostAsJsonAsync("/api/projects/not-a-project/work-plan/reorganizations",
            new { replyJson = "{}", policyRevision = 1, policySha256 = "", expectedSourceSha256 = "", expectedPlanSha256 = "" },
            Token), HttpStatusCode.BadRequest, "INVALID_ID");
    }
}
