using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

public sealed class PlanningEndpointTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    internal static async Task Refused(HttpResponseMessage response, HttpStatusCode status, string code) =>
        Assert.Equal((status, code), (response.StatusCode, await ProjectEndpointTests.ErrorOf(response)));

    private Task<(HttpClient Client, string Url, int Version, string Sha)> ApprovedAsync() => ApprovedAsync(host);

    /// <summary>A project with an approved specification; returns its URL, version and hash.</summary>
    internal static async Task<(HttpClient Client, string Url, int Version, string Sha)> ApprovedAsync(TestHost testHost)
    {
        var project = await testHost.SeedProjectAsync();
        var client = testHost.CreateAuthenticatedClient();
        var url = $"/api/projects/{project.Id}";
        await Json(await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0 }, Token));
        await Json(await client.PostAsJsonAsync(url + "/interview/turns",
            new { expectedSequence = 1, message = "Just me, on my laptop." }, Token));
        var spec = (await Json(await client.PostAsJsonAsync(url + "/interview/specifications", new { expectedSequence = 3 }, Token)))
            .GetProperty("specification");
        var (version, sha) = (spec.GetProperty("version").GetInt32(), spec.GetProperty("sha256").GetString()!);
        await Json(await client.PostAsJsonAsync(url + "/interview/approval", new { version, sha256 = sha }, Token));
        return (client, url, version, sha);
    }

    internal static async Task<JsonElement> RecommendAndApproveAsync(HttpClient client, string url, int version, string sha,
        string topic)
    {
        var proposal = await Json(await client.PostAsJsonAsync(url + "/architecture-decisions/recommend",
            new { schemaVersion = 1, specificationVersion = version, specificationSha256 = sha, topic, expectedRevision = 0 }, Token));
        var hash = proposal.GetProperty("proposalSha256").GetString();
        return await Json(await client.PostAsJsonAsync($"{url}/architecture-decisions/{topic}/review", new
        {
            schemaVersion = 1,
            expectedRevision = 1,
            proposalSha256 = hash,
            action = "Approve",
            selectedOptionId = "static-site",
            confirmation = "APPROVE " + hash,
        }, Token));
    }

    internal static async Task<JsonElement> PlanAsync(HttpClient client, string url, int version, string sha)
    {
        var readiness = await client.GetFromJsonAsync<JsonElement>(url + "/architecture-readiness", Token);
        var plan = await Json(await client.PostAsJsonAsync(url + "/implementation-plan/generate", new
        {
            schemaVersion = 1,
            specificationVersion = version,
            specificationSha256 = sha,
            architectureSha256 = readiness.GetProperty("architectureSha256").GetString(),
            expectedRevision = 0,
        }, Token));
        var hash = plan.GetProperty("planSha256").GetString();
        return await Json(await client.PostAsJsonAsync(url + "/implementation-plan/approve",
            new { schemaVersion = 1, expectedRevision = 1, planSha256 = hash, confirmation = "APPROVE " + hash }, Token));
    }

    [Fact]
    public async Task Architect_and_lead_turn_the_approved_specification_into_an_approved_plan()
    {
        var (client, url, version, sha) = await ApprovedAsync();

        var stack = await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        var partial = await client.GetFromJsonAsync<JsonElement>(url + "/architecture-readiness", Token);
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        var approved = await PlanAsync(client, url, version, sha);
        var snapshot = await client.GetFromJsonAsync<JsonElement>(url + "/implementation-plan", Token);
        var handoffs = await client.GetFromJsonAsync<JsonElement>(url + "/handoffs", Token);
        var leases = await client.GetFromJsonAsync<JsonElement>(url + "/inference-leases", Token);

        Assert.Equal(("Approved", "static-site", true), (stack.GetProperty("status").GetString(),
            stack.GetProperty("selectedOptionId").GetString(), stack.GetProperty("specificationCurrent").GetBoolean()));
        Assert.Equal("Incomplete", partial.GetProperty("status").GetString());
        Assert.Equal(("Approved", true), (approved.GetProperty("status").GetString(), approved.GetProperty("current").GetBoolean()));
        Assert.Equal("notes-page", approved.GetProperty("outline").GetProperty("tasks")[0].GetProperty("id").GetString());
        Assert.Equal("Ready", snapshot.GetProperty("architecture").GetProperty("status").GetString());
        Assert.Single(snapshot.GetProperty("history").EnumerateArray());
        Assert.Equal(["SpecificationHandoff", "ArchitectureProposalSaved", "ArchitectureProposalSaved", "PlanProposed", "PlanApproved"],
            handoffs.GetProperty("handoffs").EnumerateArray().Select(h => h.GetProperty("kind").GetString()));
        Assert.All(handoffs.GetProperty("handoffs").EnumerateArray(), h => Assert.True(h.GetProperty("current").GetBoolean()));
        var roles = leases.GetProperty("leases").EnumerateArray().Select(l => l.GetProperty("role").GetString()).ToList();
        Assert.Equal((2, 1), (roles.Count(r => r == "SolutionArchitect"), roles.Count(r => r == "TechnicalLead")));
        Assert.Contains(host.Chat.SystemPrompts, p => p.Contains("You are the Solution Architect", StringComparison.Ordinal));
        Assert.Contains(host.Chat.SystemPrompts, p => p.Contains("You are the Technical Lead", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reopening_a_decision_makes_the_plan_and_its_handoffs_stale()
    {
        var (client, url, version, sha) = await ApprovedAsync();
        await RecommendAndApproveAsync(client, url, version, sha, "technology-stack");
        await RecommendAndApproveAsync(client, url, version, sha, "architecture-style");
        await PlanAsync(client, url, version, sha);

        await Json(await client.PostAsJsonAsync(url + "/architecture-decisions/recommend",
            new { schemaVersion = 1, specificationVersion = version, specificationSha256 = sha, topic = "architecture-style", expectedRevision = 1 },
            Token));
        var plan = (await client.GetFromJsonAsync<JsonElement>(url + "/implementation-plan", Token)).GetProperty("plan");
        var handoffs = await client.GetFromJsonAsync<JsonElement>(url + "/handoffs", Token);
        var history = await client.GetFromJsonAsync<JsonElement>(url + "/architecture-decisions/architecture-style/history", Token);

        Assert.Equal(("STALE_APPROVALS", false), (plan.GetProperty("effectiveStatus").GetString(), plan.GetProperty("current").GetBoolean()));
        Assert.All(handoffs.GetProperty("handoffs").EnumerateArray().Where(h => h.GetProperty("kind").GetString()!.StartsWith("Plan", StringComparison.Ordinal)),
            h => Assert.False(h.GetProperty("current").GetBoolean()));
        Assert.Equal(["Superseded", "Proposed"], history.GetProperty("decisions").EnumerateArray().Select(d => d.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Stale_or_unapproved_requests_are_refused_before_any_model_call()
    {
        var (client, url, version, sha) = await ApprovedAsync();
        var leasesBefore = (await client.GetFromJsonAsync<JsonElement>(url + "/inference-leases", Token)).GetProperty("leases").GetArrayLength();

        await Refused(await client.PostAsJsonAsync(url + "/architecture-decisions/recommend",
            new { schemaVersion = 1, specificationVersion = version, specificationSha256 = Sha256Hex.Of("x").Value, topic = "technology-stack", expectedRevision = 0 },
            Token), HttpStatusCode.Conflict, "SPECIFICATION_CONFLICT");
        await Refused(await client.PostAsJsonAsync(url + "/architecture-decisions/recommend",
            new { schemaVersion = 1, specificationVersion = version, specificationSha256 = sha, topic = "database", expectedRevision = 0 },
            Token), HttpStatusCode.BadRequest, "INVALID_INPUT");
        await Refused(await client.PostAsJsonAsync(url + "/architecture-decisions/recommend",
            new { schemaVersion = 1, specificationVersion = version, specificationSha256 = sha, topic = "technology-stack", expectedRevision = 3 },
            Token), HttpStatusCode.Conflict, "STALE_DECISION");
        await Refused(await client.PostAsJsonAsync(url + "/implementation-plan/generate", new
        {
            schemaVersion = 1,
            specificationVersion = version,
            specificationSha256 = sha,
            architectureSha256 = Sha256Hex.Of("x").Value,
            expectedRevision = 0,
        }, Token), HttpStatusCode.Conflict, "ARCHITECTURE_CONFLICT");

        var leasesAfter = (await client.GetFromJsonAsync<JsonElement>(url + "/inference-leases", Token)).GetProperty("leases").GetArrayLength();
        Assert.Equal(leasesBefore, leasesAfter);
    }

    [Fact]
    public async Task Owner_proposals_and_reviews_follow_the_v1_rules()
    {
        var (client, url, version, sha) = await ApprovedAsync();
        object Proposal(string? profile) => new
        {
            schemaVersion = 1,
            specificationVersion = version,
            specificationSha256 = sha,
            topic = "technology-stack",
            recommendedOptionId = "web",
            rationale = "Owner choice.",
            expectedRevision = 0,
            options = new[]
            {
                new { id = "web", label = "Web page", benefit = "Simple", tradeoff = "Offline only", runtimeProfileId = profile },
                new { id = "desktop", label = "Desktop app", benefit = "Native", tradeoff = "Packaging", runtimeProfileId = (string?)null },
            },
        };

        await Refused(await client.PostAsJsonAsync(url + "/architecture-decisions", Proposal("cobol"), Token),
            HttpStatusCode.BadRequest, "INVALID_PROFILE");
        var created = await client.PostAsJsonAsync(url + "/architecture-decisions", Proposal("static-web"), Token);
        var proposal = await Json(created);
        var hash = proposal.GetProperty("proposalSha256").GetString();
        await Refused(await client.PostAsJsonAsync(url + "/architecture-decisions/technology-stack/review", new
        {
            schemaVersion = 1,
            expectedRevision = 1,
            proposalSha256 = hash,
            action = "Approve",
            selectedOptionId = "web",
            confirmation = "DEFER " + hash,
        }, Token), HttpStatusCode.Conflict, "APPROVAL_MISMATCH");
        var deferred = await Json(await client.PostAsJsonAsync(url + "/architecture-decisions/technology-stack/review", new
        {
            schemaVersion = 1,
            expectedRevision = 1,
            proposalSha256 = hash,
            action = "Defer",
            confirmation = "DEFER " + hash,
        }, Token));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.EndsWith("/architecture-decisions/technology-stack/history", created.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("Deferred", deferred.GetProperty("status").GetString());
        var handoffs = await client.GetFromJsonAsync<JsonElement>(url + "/handoffs", Token);
        Assert.DoesNotContain(handoffs.GetProperty("handoffs").EnumerateArray(), h => h.GetProperty("kind").GetString() == "ArchitectureProposalSaved");
    }

    [Fact]
    public async Task Approved_architecture_skill_reaches_the_architect_and_its_use_is_recorded()
    {
        var (client, url, version, sha) = await ApprovedAsync();
        var reviews = await client.GetFromJsonAsync<JsonElement>(url + "/skill-reviews", Token);
        var hash = reviews.GetProperty("skills").EnumerateArray()
            .Single(s => s.GetProperty("skill").GetProperty("name").GetString() == "architecture-tradeoffs")
            .GetProperty("reviewSha256").GetString();
        await Json(await client.PostAsJsonAsync(url + "/skill-reviews/architecture-tradeoffs", new
        {
            schemaVersion = 1,
            expectedRevision = 0,
            reviewSha256 = hash,
            decision = "ApproveLocalUse",
            confirmation = "APPROVE LOCAL USE " + hash,
            localUsePermissionConfirmed = true,
        }, Token));
        object Request(string skill) => new
        {
            schemaVersion = 1,
            specificationVersion = version,
            specificationSha256 = sha,
            topic = "technology-stack",
            expectedRevision = 0,
            skill = new { name = skill, reviewRevision = 1, reviewSha256 = hash, requestId = HexId.New() },
        };

        await Refused(await client.PostAsJsonAsync(url + "/architecture-decisions/recommend", Request("requirements-discovery"), Token),
            HttpStatusCode.BadRequest, "SKILL_SCOPE_DENIED");
        await Json(await client.PostAsJsonAsync(url + "/architecture-decisions/recommend", Request("architecture-tradeoffs"), Token));
        var uses = await client.GetFromJsonAsync<JsonElement>(url + "/skill-uses", Token);

        var use = Assert.Single(uses.GetProperty("uses").EnumerateArray());
        Assert.Equal(("ResponseReturned", "architecture-recommendation", "SolutionArchitect"), (use.GetProperty("status").GetString(),
            use.GetProperty("operation").GetString(), use.GetProperty("role").GetString()));
        Assert.Contains(host.Chat.SystemPrompts, p => p.Contains("You are the Solution Architect", StringComparison.Ordinal) &&
            p.Contains("OWNER-REVIEWED INSTRUCTION CONTEXT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Runtime_profiles_are_published_and_none_is_executable()
    {
        var client = host.CreateAuthenticatedClient();

        var registry = await client.GetFromJsonAsync<JsonElement>("/api/runtime-profiles", Token);
        var staticWeb = await client.GetFromJsonAsync<JsonElement>("/api/runtime-profiles/static-web", Token);
        var missing = await client.GetAsync("/api/runtime-profiles/cobol", Token);

        Assert.False(registry.GetProperty("registryExecutionAvailable").GetBoolean());
        Assert.All(registry.GetProperty("profiles").EnumerateArray(), p => Assert.False(p.GetProperty("executableViaRegistry").GetBoolean()));
        Assert.Equal("static-web", staticWeb.GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
