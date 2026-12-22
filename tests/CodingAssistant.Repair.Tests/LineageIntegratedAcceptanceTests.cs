using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class LineageIntegratedAcceptanceTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Fact]
    public async Task Initial_lineage_admission_contention_consumes_once_and_new_host_recovers_unscheduled_job_without_replay()
    {
        var first = TestHost.Open(retainDataDirectory: true);
        var directory = first.DataDirectory;
        try
        {
            ProjectId project;
            string rootRun;
            string sessionId;
            string authorizationId;
            string approvalHash;
            string childRun;
            JobId jobId;
            DelegatedRepairRequest exact;
            string model;
            string digest;
            using (first)
            {
                var fixture = new LineageIntegratedAcceptanceTests(first);
                (project, rootRun, _) = await fixture.SeedAsync();
                using var client = first.CreateAuthenticatedClient();
                var (session, authority, request) = await fixture.PrepareLineageRepairAsync(project, rootRun, client, 3);
                sessionId = session.Id;
                authorizationId = request.GrantId!;
                approvalHash = authority.ApprovalSha256;
                exact = request;
                model = TestHost.InstalledModels[0];
                digest = (await first.Services.GetRequiredService<IModelCatalog>().DigestAsync(model, Token))!;
                var store = first.Services.GetRequiredService<IRepairCycleStore>();
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var attempts = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
                {
                    await release.Task.WaitAsync(Token);
                    return await store.AdmitDelegatedAsync(project, sessionId, exact, model, digest, DateTimeOffset.UtcNow, Token);
                }, Token)).ToArray();
                var competing = Task.Run(async () =>
                {
                    await release.Task.WaitAsync(Token);
                    await Assert.ThrowsAsync<DomainException>(() => store.AdmitDelegatedAsync(project, sessionId,
                        exact with { DecisionId = HexId.New() }, model, digest, DateTimeOffset.UtcNow, Token));
                }, Token);
                var calls = first.Chat.EngineerCalls;
                release.TrySetResult();
                var results = await Task.WhenAll(attempts);
                await competing;
                var winner = Assert.Single(results, result => result.Created);
                jobId = winner.Cycle;
                Assert.All(results, result => Assert.Equal(jobId, result.Cycle));
                var lineage = await first.Services.GetRequiredService<ILineageRepairStore>().GetAsync(project, authorizationId, Token);
                childRun = Assert.Single(lineage.Admissions).ChildRunId;
                Assert.Equal(2, lineage.Convergence!.RemainingAdmissions);
                Assert.Equal(calls, first.Chat.EngineerCalls);
                // Store admission intentionally bypasses scheduling: simulate loss of the process between
                // the atomic admission commit and the in-memory queue notification.
                Assert.Equal(JobState.Queued, (await first.Services.GetRequiredService<IJobStore>().FindAsync(jobId, Token))!.State);
            }

            using var reopened = TestHost.Open(directory, retainDataDirectory: true);
            using var restarted = reopened.CreateAuthenticatedClient();
            var persisted = await restarted.GetFromJsonAsync<LineageRepairView>(
                $"/api/projects/{project}/collaboration/lineage-repair/{authorizationId}", Token);
            Assert.NotNull(persisted);
            Assert.Equal(approvalHash, persisted.ApprovalSha256);
            Assert.Equal(jobId.Value, Assert.Single(persisted.Admissions).JobId);
            Assert.False(persisted.Current);
            Assert.False(persisted.AutomaticContinuationEnabled);
            Assert.Equal("Escalated", persisted.Convergence!.State);
            Assert.Equal(2, persisted.Convergence.RemainingAdmissions);
            Assert.Equal(JobState.Interrupted, (await reopened.Services.GetRequiredService<IJobStore>().FindAsync(jobId, Token))!.State);
            var again = await reopened.Services.GetRequiredService<IRepairCycleStore>().AdmitDelegatedAsync(project,
                sessionId, exact, model, digest, DateTimeOffset.UtcNow, Token);
            Assert.False(again.Created);
            Assert.Equal(jobId, again.Cycle);
            Assert.Equal(0, reopened.Chat.EngineerCalls);
            var references = await restarted.GetFromJsonAsync<JsonElement>(
                $"/api/projects/{project}/collaboration/{sessionId}/lineage-repair", Token);
            Assert.Equal(authorizationId, Assert.Single(references.GetProperty("authorizationIds").EnumerateArray()).GetString());
            using var anonymous = reopened.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(
                $"/api/projects/{project}/collaboration/{sessionId}/lineage-repair", Token)).StatusCode);
            var other = await reopened.SeedProjectAsync();
            Assert.Equal(HttpStatusCode.NotFound, (await restarted.GetAsync(
                $"/api/projects/{other.Id}/collaboration/{sessionId}/lineage-repair", Token)).StatusCode);
            var factory = reopened.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await factory.CreateDbContextAsync(Token);
            var history = await restarted.GetFromJsonAsync<JsonElement>($"/api/projects/{project}/repair-cycles", Token);
            Assert.Equal(jobId.Value, Field(Assert.Single(history.GetProperty("cycles").EnumerateArray()), "id"));
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/projects/{project}/repair-cycles", Token)).StatusCode);
            var unrelated = await restarted.GetFromJsonAsync<JsonElement>($"/api/projects/{other.Id}/repair-cycles", Token);
            Assert.Empty(unrelated.GetProperty("cycles").EnumerateArray());
            Assert.Equal(2, await db.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
            Assert.Empty(await db.EngineeringSourceWrites.Where(w => w.RunId == childRun).ToListAsync(Token));
            Assert.True(await db.EngineeringRuns.AnyAsync(r => r.Id == rootRun && r.ProjectId == project, Token));
        }
        finally
        {
            first.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Delivery_reports_both_current_independent_reviews_and_refuses_missing_receipt_without_promoting_acceptance()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var lead = await RunLeadAsync(project, run, client);
        var qa = await RunQaAsync(project, run, client);
        var delivery = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
        var reviews = delivery.GetProperty("independentReviews").EnumerateArray().ToArray();
        Assert.Equal(2, reviews.Length);
        Assert.All(reviews, review =>
        {
            Assert.True(review.GetProperty("current").GetBoolean());
            Assert.Equal(run, Field(review, "runId"));
            Assert.Equal(Field(delivery, "sourceSha256"), Field(review, "sourceSha256"));
            Assert.Equal(1, review.GetProperty("acceptedReports").GetInt32());
        });
        Assert.Contains(reviews, review => Field(review, "reviewId") == lead.Id);
        Assert.Contains(reviews, review => Field(review, "reviewId") == qa.Id);
        Assert.DoesNotContain("INDEPENDENT_REVIEWS_REQUIRED", delivery.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        Assert.Contains("QUALIFIED_VERIFICATION_REQUIRED", delivery.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        Assert.Contains("PRODUCT_ACCEPTANCE_REQUIRED", delivery.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        Assert.False(delivery.GetProperty("verified").GetBoolean());
        Assert.False(delivery.GetProperty("deliveryAllowed").GetBoolean());
        var leaseId = Assert.Single(qa.Reports).LeaseId;
        await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await db.InferenceLeases.Where(l => l.Id == leaseId).ExecuteDeleteAsync(Token);
        }

        var damaged = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
        var staleQa = Assert.Single(damaged.GetProperty("independentReviews").EnumerateArray(), r => Field(r, "role") == "QaEngineer");
        Assert.False(staleQa.GetProperty("current").GetBoolean());
        Assert.Contains("INDEPENDENT_REVIEWS_REQUIRED", damaged.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()));
        Assert.False(damaged.GetProperty("deliveryAllowed").GetBoolean());
    }
}
