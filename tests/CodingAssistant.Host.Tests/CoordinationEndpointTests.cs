using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Tests.Shared;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>Real authenticated Host, isolated storage and scripted chat only.
/// No model server, generated application execution or existing owner project.</summary>
public sealed class CoordinationEndpointTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Planning_is_explicit_and_source_requires_separate_confirmation_before_durable_review_chain()
    {
        using var host = new TestHost();
        using var unauthenticated = host.CreateClient();
        var (client, url, version, sha) = await ApprovedAsync(host);
        using (client)
        {
            var endpoint = url + "/coordination";
            using var denied = await unauthenticated.GetAsync(endpoint, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            var empty = await ReadAsync(client, endpoint);
            Assert.Equal(JsonValueKind.Null, empty.GetProperty("planning").ValueKind);
            Assert.Equal(JsonValueKind.Null, empty.GetProperty("source").ValueKind);
            var planning = await Json(await client.PostAsJsonAsync(endpoint + "/preview",
                new { phase = "Planning", durationMinutes = 60 }, Token));
            Assert.Equal("Proposed", planning.GetProperty("state").GetString());
            Assert.Empty(planning.GetProperty("operations").EnumerateArray());
            var grantId = planning.GetProperty("grantId").GetString()!;
            var digest = planning.GetProperty("bindingSha256").GetString()!;
            var revision = planning.GetProperty("revision").GetInt32();
            var phase = "Planning";
            var wrong = await client.PostAsJsonAsync(endpoint + "/approve",
                new { phase, grantId, revision, bindingSha256 = digest, confirmation = "wrong" }, Token);
            Assert.False(wrong.IsSuccessStatusCode);
            await Json(await client.PostAsJsonAsync(endpoint + "/approve",
                new { phase, grantId, revision, bindingSha256 = digest, confirmation = "APPROVE COORDINATION " + digest }, Token));
            foreach (var topic in new[] { "technology-stack", "architecture-style" })
            {
                var operation = topic == "technology-stack" ? "RecommendTechnologyStack" : "RecommendArchitectureStyle";
                await WaitAsync(client, endpoint, "planning", g => Finished(g, operation));
                var decisions = await ReadAsync(client, url + "/architecture-decisions");
                var proposal = decisions.GetProperty("decisions").EnumerateArray().Single(d => d.GetProperty("topic").GetString() == topic);
                Assert.Equal("Proposed", proposal.GetProperty("status").GetString());
                var hash = proposal.GetProperty("proposalSha256").GetString();
                await Json(await client.PostAsJsonAsync(url + "/architecture-decisions/" + topic + "/review", new
                {
                    schemaVersion = 1,
                    expectedRevision = 1,
                    proposalSha256 = hash,
                    action = "Approve",
                    selectedOptionId = "static-site",
                    confirmation = "APPROVE " + hash,
                }, Token));
            }

            await WaitAsync(client, endpoint, "planning", g => Finished(g, "DraftPlan"));
            var plan = (await ReadAsync(client, url + "/implementation-plan")).GetProperty("plan");
            Assert.Equal("Proposed", plan.GetProperty("status").GetString());
            var planSha256 = plan.GetProperty("planSha256").GetString()!;
            await Json(await client.PostAsJsonAsync(url + "/implementation-plan/approve",
                new { schemaVersion = 1, expectedRevision = 1, planSha256, confirmation = "APPROVE " + planSha256 }, Token));
            await WaitAsync(client, endpoint, "planning", g => g.GetProperty("state").GetString() == "Completed");

            var source = await Json(await client.PostAsJsonAsync(endpoint + "/preview",
                new { phase = "SourceAndReview", durationMinutes = 60 }, Token));
            grantId = source.GetProperty("grantId").GetString()!;
            digest = source.GetProperty("bindingSha256").GetString()!;
            revision = source.GetProperty("revision").GetInt32();
            phase = "SourceAndReview";
            await Json(await client.PostAsJsonAsync(endpoint + "/approve",
                new { phase, grantId, revision, bindingSha256 = digest, confirmation = "APPROVE COORDINATION " + digest }, Token));
            Assert.Equal(0, host.Chat.EngineerCalls);
            Assert.Empty((await ReadAsync(client, endpoint)).GetProperty("source").GetProperty("operations").EnumerateArray());
            var preview = await Json(await client.PostAsJsonAsync(endpoint + "/source-preview",
                new { grantId, revision, bindingSha256 = digest }, Token));
            var confirmation = preview.GetProperty("confirmation").GetString();
            var decision = new { grantId, revision, grantSha256 = digest, planRevision = 1, planSha256, confirmation };
            var refused = await client.PostAsJsonAsync(endpoint + "/source-confirm",
                new { grantId, revision, grantSha256 = digest, planRevision = 1, planSha256, confirmation = "wrong" }, Token);
            Assert.False(refused.IsSuccessStatusCode);
            var admitted = await Json(await client.PostAsJsonAsync(endpoint + "/source-confirm", decision, Token));
            var duplicate = await Json(await client.PostAsJsonAsync(endpoint + "/source-confirm", decision, Token));
            Assert.True(admitted.GetProperty("created").GetBoolean());
            Assert.False(duplicate.GetProperty("created").GetBoolean());
            Assert.Equal(admitted.GetProperty("jobId").GetString(), duplicate.GetProperty("jobId").GetString());
            var finished = await WaitAsync(client, endpoint, "source", g => g.GetProperty("state").GetString() == "Completed");
            Assert.Equal(new[] { "AdmitInitialSource", "LeadReview", "QaReview" },
                finished.GetProperty("operations").EnumerateArray().Select(o => o.GetProperty("operation").GetString()));
            Assert.All(finished.GetProperty("operations").EnumerateArray(), o =>
            {
                Assert.True(o.GetProperty("durableSuccessPair").GetBoolean());
                Assert.True(o.GetProperty("receiptPresent").GetBoolean());
            });
            Assert.False(finished.GetProperty("executionEnabled").GetBoolean());
            Assert.False(finished.GetProperty("mayReplay").GetBoolean());
            Assert.Equal(1, host.Chat.EngineerCalls);
            var exact = await ReadAsync(client, endpoint + "/grants/" + grantId + "?phase=SourceAndReview");
            Assert.Equal(digest, exact.GetProperty("bindingSha256").GetString());
            var other = await host.SeedProjectAsync("Other project");
            using var cross = await client.GetAsync("/api/projects/" + other.Id + "/coordination/grants/" + grantId + "?phase=SourceAndReview", Token);
            Assert.False(cross.IsSuccessStatusCode);
        }
    }

    private static bool Finished(JsonElement grant, string operation) => grant.GetProperty("operations").EnumerateArray()
        .Any(o => o.GetProperty("operation").GetString() == operation && o.GetProperty("durableSuccessPair").GetBoolean() &&
            o.GetProperty("receiptPresent").GetBoolean());

    private static Task<JsonElement> ReadAsync(HttpClient client, string path) => client.GetFromJsonAsync<JsonElement>(path, Token);

    private static async Task<JsonElement> WaitAsync(HttpClient client, string endpoint, string phase, Func<JsonElement, bool> done)
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TestLimits.Stuck)
        {
            var grant = (await ReadAsync(client, endpoint)).GetProperty(phase);
            if (done(grant))
            {
                return grant;
            }

            Assert.DoesNotContain(grant.GetProperty("state").GetString(), new[] { "Interrupted", "Revoked", "Expired" });
            await Task.Delay(50, Token);
        }
        throw new TimeoutException("No exact durable coordination outcome: " + (await ReadAsync(client, endpoint)).GetRawText());
    }
}
