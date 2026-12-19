using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

public sealed class DiscoveryEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Interview_draft_and_approval_hand_the_specification_to_the_architect()
    {
        var project = await host.SeedProjectAsync();
        var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{project.Id}";

        var first = await Json(await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0 }, Token));
        var second = await Json(await client.PostAsJsonAsync(url + "/interview/turns",
            new { expectedSequence = 1, message = "Just me, on my laptop." }, Token));
        var drafted = await Json(await client.PostAsJsonAsync(url + "/interview/specifications", new { expectedSequence = 3 }, Token));
        var spec = drafted.GetProperty("specification");
        var approved = await Json(await client.PostAsJsonAsync(url + "/interview/approval",
            new { version = spec.GetProperty("version").GetInt32(), sha256 = spec.GetProperty("sha256").GetString() }, Token));
        var handoffs = await client.GetFromJsonAsync<JsonElement>(url + "/handoffs", Token);
        var models = await client.GetFromJsonAsync<JsonElement>(url + "/agent-models", Token);
        var leases = await client.GetFromJsonAsync<JsonElement>(url + "/inference-leases", Token);

        Assert.Equal("assistant", first.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("single", first.GetProperty("messages")[0].GetProperty("choice").GetProperty("kind").GetString());
        Assert.Equal(3, second.GetProperty("lastSequence").GetInt32());
        Assert.Equal("Approved", approved.GetProperty("specification").GetProperty("status").GetString());
        var handoff = Assert.Single(handoffs.GetProperty("handoffs").EnumerateArray());
        Assert.Equal(("SpecificationHandoff", "ProductOwner", "SolutionArchitect", true),
            (handoff.GetProperty("kind").GetString(), handoff.GetProperty("from").GetString(),
                handoff.GetProperty("to").GetString(), handoff.GetProperty("current").GetBoolean()));
        var owner = models.GetProperty("agents")[0];
        Assert.Equal("Pinned interview model", owner.GetProperty("source").GetString());
        Assert.Equal(3, leases.GetProperty("leases").GetArrayLength());
        Assert.All(leases.GetProperty("leases").EnumerateArray(), l =>
            Assert.Equal(("ProductOwner", "ResponseAccepted"), (l.GetProperty("role").GetString(), l.GetProperty("state").GetString())));
        Assert.Contains(host.Chat.SystemPrompts, p => p.Contains("Role: Product Owner") && p.Contains("PRODUCT DISCOVERY"));
    }

    [Fact]
    public async Task Stale_turn_and_uninstalled_model_are_refused()
    {
        var project = await host.SeedProjectAsync();
        var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{project.Id}/interview/turns";

        var missing = await client.PostAsJsonAsync(url, new { expectedSequence = 0, model = "absent:7b" }, Token);
        await Json(await client.PostAsJsonAsync(url, new { expectedSequence = 0 }, Token));
        var stale = await client.PostAsJsonAsync(url, new { expectedSequence = 0 }, Token);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "MODEL_NOT_INSTALLED"),
            (missing.StatusCode, await ProjectEndpointTests.ErrorOf(missing)));
        Assert.Equal((HttpStatusCode.Conflict, "STALE_INTERVIEW"), (stale.StatusCode, await ProjectEndpointTests.ErrorOf(stale)));
    }

    [Fact]
    public async Task Approved_skill_reaches_the_model_and_its_use_is_recorded()
    {
        var project = await host.SeedProjectAsync();
        var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{project.Id}";
        await Json(await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0 }, Token));

        var reviews = await client.GetFromJsonAsync<JsonElement>(url + "/skill-reviews", Token);
        var discovery = reviews.GetProperty("skills").EnumerateArray()
            .Single(s => s.GetProperty("skill").GetProperty("name").GetString() == "requirements-discovery");
        var hash = discovery.GetProperty("reviewSha256").GetString();
        var review = await Json(await client.PostAsJsonAsync(url + "/skill-reviews/requirements-discovery", new
        {
            schemaVersion = 1,
            expectedRevision = 0,
            reviewSha256 = hash,
            decision = "ApproveLocalUse",
            confirmation = "APPROVE LOCAL USE " + hash,
            localUsePermissionConfirmed = true,
        }, Token));
        await Json(await client.PostAsJsonAsync(url + "/interview/turns", new
        {
            expectedSequence = 1,
            message = "Personal notes.",
            skill = new { name = "requirements-discovery", reviewRevision = 1, reviewSha256 = hash, requestId = HexId.New() },
        }, Token));
        var uses = await client.GetFromJsonAsync<JsonElement>(url + "/skill-uses", Token);

        Assert.Equal("ApprovedLocalReviewNotActive", review.GetProperty("status").GetString());
        var use = Assert.Single(uses.GetProperty("uses").EnumerateArray());
        Assert.Equal(("ResponseReturned", "interview-turn"),
            (use.GetProperty("status").GetString(), use.GetProperty("operation").GetString()));
        Assert.Contains(host.Chat.SystemPrompts, p => p.Contains("OWNER-REVIEWED INSTRUCTION CONTEXT") &&
            p.Contains("Identify the user outcome"));
    }

    [Fact]
    public async Task Roster_and_skill_catalog_are_published()
    {
        var client = host.CreateAuthenticatedClient();

        var roster = await client.GetFromJsonAsync<JsonElement>("/api/agents/roster", Token);
        var skills = await client.GetFromJsonAsync<JsonElement>("/api/agents/skills", Token);

        Assert.Equal(6, roster.GetProperty("agents").GetArrayLength());
        Assert.All(roster.GetProperty("agents").EnumerateArray(), a => Assert.False(a.GetProperty("canExecuteCode").GetBoolean()));
        Assert.Equal(3, skills.GetProperty("skills").GetArrayLength());
    }
}
