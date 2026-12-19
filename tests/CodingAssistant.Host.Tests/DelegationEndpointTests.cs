using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

public sealed class DelegationEndpointTests(TestHost host) : IClassFixture<TestHost>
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

    private static async Task<JsonElement> ProposeAsync(HttpClient client, string url, string planSha, int expectedRevision = 0) =>
        await Json(await client.PostAsJsonAsync(url + "/engineering-delegation/propose",
            new { expectedRevision, planSha256 = planSha, operations = new[] { "WriteSource", "SendMessage" } }, Token));

    [Fact]
    public async Task Owner_proposes_approves_and_revokes_the_exact_policy()
    {
        var (client, url, planSha) = await PlannedAsync();

        var proposed = await ProposeAsync(client, url, planSha);
        var hash = proposed.GetProperty("policySha256").GetString();
        var approved = await Json(await client.PostAsJsonAsync(url + "/engineering-delegation/approve",
            new { revision = 1, policySha256 = hash, confirmation = "APPROVE " + hash }, Token));
        var current = await client.GetFromJsonAsync<JsonElement>(url + "/engineering-delegation", Token);
        var revoked = await Json(await client.PostAsJsonAsync(url + "/engineering-delegation/revoke",
            new { revision = 1, policySha256 = hash, confirmation = "REVOKE " + hash }, Token));
        var activity = await client.GetFromJsonAsync<JsonElement>(url + "/activity", Token);

        Assert.Equal(["SendMessage", "WriteSource"], proposed.GetProperty("operations").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal(("Approved", true), (approved.GetProperty("status").GetString(), approved.GetProperty("current").GetBoolean()));
        Assert.Equal(hash, current.GetProperty("policy").GetProperty("policySha256").GetString());
        Assert.Equal("Revoked", revoked.GetProperty("effectiveStatus").GetString());
        var kinds = activity.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("kind").GetString()).ToList();
        Assert.Equal(["DelegationProposed", "DelegationApproved", "DelegationRevoked"], kinds.Where(k => k!.StartsWith("Delegation", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Wrong_phrase_stale_plan_and_stale_revision_are_refused()
    {
        var (client, url, planSha) = await PlannedAsync();

        await Refused(await client.PostAsJsonAsync(url + "/engineering-delegation/propose",
            new { expectedRevision = 0, planSha256 = planSha, operations = new[] { "Deploy" } }, Token),
            HttpStatusCode.BadRequest, "INVALID_INPUT");
        await Refused(await client.PostAsJsonAsync(url + "/engineering-delegation/propose",
            new { expectedRevision = 0, planSha256 = new string('0', 64), operations = new[] { "SendMessage" } }, Token),
            HttpStatusCode.Conflict, "STALE_IMPLEMENTATION_PLAN");
        var proposed = await ProposeAsync(client, url, planSha);
        var hash = proposed.GetProperty("policySha256").GetString();
        await Refused(await client.PostAsJsonAsync(url + "/engineering-delegation/propose",
            new { expectedRevision = 0, planSha256 = planSha, operations = new[] { "SendMessage" } }, Token),
            HttpStatusCode.Conflict, "STALE_DELEGATION_POLICY");
        await Refused(await client.PostAsJsonAsync(url + "/engineering-delegation/approve",
            new { revision = 1, policySha256 = hash, confirmation = "REVOKE " + hash }, Token),
            HttpStatusCode.Conflict, "APPROVAL_MISMATCH");
        var second = await ProposeAsync(client, url, planSha, expectedRevision: 1);
        var history = await client.GetFromJsonAsync<JsonElement>(url + "/engineering-delegation/history", Token);

        Assert.Equal(2, second.GetProperty("revision").GetInt32());
        Assert.Equal([("Superseded", false), ("Proposed", true)], history.GetProperty("history").EnumerateArray()
            .Select(p => (p.GetProperty("status").GetString(), p.GetProperty("current").GetBoolean())));
    }

    [Fact]
    public async Task Delegation_needs_an_approved_plan()
    {
        var (client, url, _, _) = await ApprovedAsync(host);

        var empty = await client.GetFromJsonAsync<JsonElement>(url + "/engineering-delegation", Token);
        await Refused(await client.PostAsJsonAsync(url + "/engineering-delegation/propose",
            new { expectedRevision = 0, planSha256 = new string('0', 64), operations = new[] { "SendMessage" } }, Token),
            HttpStatusCode.Conflict, "PLAN_NOT_APPROVED");
        await Refused(await client.PostAsJsonAsync(url + "/engineering-delegation/revoke",
            new { revision = 1, policySha256 = new string('0', 64), confirmation = "REVOKE " + new string('0', 64) }, Token),
            HttpStatusCode.NotFound, "NOT_FOUND");

        Assert.Equal(JsonValueKind.Null, empty.GetProperty("policy").ValueKind);
    }
}
