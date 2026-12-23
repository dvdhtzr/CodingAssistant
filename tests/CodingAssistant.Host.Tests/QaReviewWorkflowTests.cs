using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class QaReviewWorkflowTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Fact]
    public async Task Qa_and_Lead_share_the_ledger_but_cannot_read_or_cancel_each_others_reviews()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(QaUrl(project) + "/latest", Token)).StatusCode);
        var lead = await RunLeadAsync(project, run, client);
        var empty = await client.GetFromJsonAsync<JsonElement>(QaUrl(project) + "/latest", Token);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("snapshot").ValueKind);
        var qa = await RunQaAsync(project, run, client);

        Assert.Equal("Reviewed", qa.State);
        Assert.Equal("NoStaticConcerns", qa.Disposition);
        Assert.Equal("RequiresTesting", qa.VerificationStatus);
        Assert.True(qa.Current);
        Assert.False(qa.Verified);
        Assert.False(qa.ExecutionEnabled);
        Assert.Equal("small:3b", qa.Model);
        Assert.Equal(lead.SourceSha256, qa.SourceSha256);
        Assert.Equal(lead.LineageSha256, qa.LineageSha256);
        Assert.NotEqual(lead.BindingSha256, qa.BindingSha256);
        var report = Assert.Single(qa.Reports);
        Assert.False(report.Assessment.Verified);
        Assert.Single(report.Assessment.ManualChecks);
        Assert.Equal(2, qa.Criteria.Count);
        Assert.All(qa.Criteria, c =>
        {
            Assert.Equal("NoLinkedConcern", c.StaticStatus);
            Assert.Equal("RequiresTesting", c.VerificationStatus);
        });

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(QaUrl(project) + "/" + lead.Id, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(LeadUrl(project) + "/" + qa.Id, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(QaUrl(project) + "/" + lead.Id + "/cancel", null, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(LeadUrl(project) + "/" + qa.Id + "/cancel", null, Token)).StatusCode);
        var latest = await client.GetFromJsonAsync<JsonElement>(LeadUrl(project) + "/latest", Token);
        Assert.Equal(lead.Id, Field(latest.GetProperty("snapshot"), "id"));
        var other = await host.SeedProjectAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(QaUrl(other.Id) + "/" + qa.Id, Token)).StatusCode);

        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var lease = await context.InferenceLeases.SingleAsync(l => l.Id == report.LeaseId, Token);
        Assert.Equal(AgentRole.QaEngineer, lease.Role);
        Assert.Equal(qa.ModelDigest, lease.ModelDigest);
        Assert.Equal(report.ResponseSha256, lease.ResponseSha256);
        Assert.Equal(qa.SourceSha256, lease.SourceSha256);
        Assert.Equal(2, await context.LeadReviews.CountAsync(r => r.ProjectId == project, Token));
    }

    [Fact]
    public async Task Qa_finding_and_positive_indicator_are_static_criterion_evidence_not_verification()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var original = host.Chat.QaReply;
        try
        {
            host.Chat.QaReply = """
                {"summary":"Static review of the notes entry page only.","findings":[{"severity":"Major",
                 "requirement":"The page lists saved notes","evidence":"The page contains a heading only.",
                 "recommendation":"Inspect the saved notes rendering.","criterionId":"notes-page:1","sourceExcerpt":"<h1>Notes</h1>"}],
                 "manualChecks":["Create a saved note and reload the page."],
                 "implementationEvidence":[{"criterionId":"notes-page:1","sourceExcerpt":"<h1>Notes</h1>",
                 "explanation":"The page includes notes markup."}],"crossFileObservations":[]}
                """;
            var qa = await RunQaAsync(project, run, client);
            Assert.Equal("StaticConcerns", qa.Disposition);
            var coverage = qa.Criteria.Single(c => c.Criterion.Id == "notes-page:1");
            Assert.Equal("EvidenceAndConcern", coverage.StaticStatus);
            Assert.Equal(1, coverage.ConcernCount);
            Assert.Equal("index.html", Assert.Single(coverage.ImplementationIndicators).Path);
            Assert.Equal("RequiresTesting", coverage.VerificationStatus);
            Assert.False(qa.Verified);
        }
        finally
        {
            host.Chat.QaReply = original;
        }
    }

    [Fact]
    public async Task Every_rejected_Qa_answer_is_recorded_with_its_reason_only()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var original = host.Chat.QaReply;
        try
        {
            host.Chat.QaReply = "{}";
            var response = await client.PostAsJsonAsync(QaUrl(project), await LeadRequestAsync(project, run), Token);
            var admitted = (await response.Content.ReadFromJsonAsync<QaReviewView>(cancellationToken: Token))!;
            var job = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(admitted.Id), Token).WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(ErrorCode.ModelOutputRejected.Code, job.ErrorCode);
            await AssertRejectionsAsync(project, admitted.Id, "QaReviewOutputRejected", "QA_SHAPE");
        }
        finally
        {
            host.Chat.QaReply = original;
        }
    }

    [Fact]
    public async Task Left_out_optional_Qa_quotes_are_recorded_as_a_count_only()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var original = host.Chat.QaReply;
        try
        {
            host.Chat.QaReply = original.Replace("\"implementationEvidence\":[]", """
                "implementationEvidence":[
                 {"criterionId":"notes-page:1","sourceExcerpt":"<h1>Notes</h1>","explanation":"The page includes notes markup."},
                 {"criterionId":"notes-page:1","sourceExcerpt":"UNPROVEN QUOTE","explanation":"This text is not in the page."},
                 {"criterionId":"invented:1","sourceExcerpt":"<h1>Notes</h1>","explanation":"This criterion is not in the plan."}]
                """, StringComparison.Ordinal);
            var qa = await RunQaAsync(project, run, client);
            Assert.Equal("Reviewed", qa.State);
            Assert.Equal("<h1>Notes</h1>", Assert.Single(Assert.Single(qa.Reports).Assessment.ImplementationEvidence).SourceExcerpt);
            await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            var saved = Assert.Single(await context.ActivityEvents.Where(e => e.ProjectId == project && e.Kind == "QaReviewEvidenceLeftOut").ToListAsync(Token));
            Assert.Equal(qa.Id, saved.ReferenceId);
            Assert.Equal("""{"path":"index.html","leftOut":2}""", saved.PayloadJson);
        }
        finally
        {
            host.Chat.QaReply = original;
        }
    }

    [Fact]
    public async Task Qa_admission_and_cancellation_use_the_shared_active_review_fence()
    {
        var (project, run, _) = await SeedAsync();
        var store = host.Services.GetRequiredService<ILeadReviewStore>();
        var request = await LeadRequestAsync(project, run);
        const string model = "small:3b";
        var digest = Sha256Hex.Of("digest:" + model).Value;
        var review = await store.AdmitAsync(project, request, model, digest, DateTimeOffset.UtcNow, Token, AgentRole.QaEngineer);
        var conflict = await Assert.ThrowsAsync<DomainException>(() => store.AdmitAsync(project, request, model,
            digest, DateTimeOffset.UtcNow, Token, AgentRole.LeadSoftwareEngineer));
        Assert.Equal(ErrorCode.BuildBusy, conflict.Error);

        using var client = host.CreateAuthenticatedClient();
        var response = await client.PostAsync(QaUrl(project) + "/" + review.Id.Value + "/cancel", null, Token);
        response.EnsureSuccessStatusCode();
        var cancelled = (await response.Content.ReadFromJsonAsync<QaReviewView>(cancellationToken: Token))!;
        Assert.Equal("Cancelled", cancelled.State);
        Assert.Empty(cancelled.Reports);
        var job = await host.Services.GetRequiredService<JobRunner>().WaitAsync(review.Id, Token)
            .WaitAsync(TestLimits.Stuck, Token);
        Assert.Equal(JobState.Cancelled, job.State);
    }

    [Fact]
    public async Task Qa_startup_interrupts_unscheduled_review_without_replay()
    {
        var (project, run, _) = await SeedAsync();
        var store = host.Services.GetRequiredService<ILeadReviewStore>();
        const string model = "small:3b";
        var review = await store.AdmitAsync(project, await LeadRequestAsync(project, run), model,
            Sha256Hex.Of("digest:" + model).Value, DateTimeOffset.UtcNow, Token, AgentRole.QaEngineer);
        await host.Services.GetRequiredService<JobRunner>().RecoverAsync(Token);
        await store.RecoverAsync(DateTimeOffset.UtcNow, Token);
        await store.RecoverAsync(DateTimeOffset.UtcNow, Token);
        var view = await store.GetQaAsync(project, review.Id, Token);
        Assert.Equal("Interrupted", view.State);
        Assert.Empty(view.Reports);
        Assert.False(view.Verified);
        var job = await host.Services.GetRequiredService<IJobStore>().FindAsync(review.Id, Token);
        Assert.NotNull(job);
        Assert.Equal(JobState.Interrupted, job.State);
    }

    [Fact]
    public async Task Qa_review_history_is_not_current_when_its_exact_model_receipt_is_lost()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var qa = await RunQaAsync(project, run, client);
        var leaseId = Assert.Single(qa.Reports).LeaseId;
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == leaseId).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ModelDigest, (string?)null), Token);
        }

        var historical = (await client.GetFromJsonAsync<QaReviewView>(QaUrl(project) + "/" + qa.Id, Token))!;
        Assert.Equal("Reviewed", historical.State);
        Assert.False(historical.Current);
        Assert.Equal("NotCurrentOrIncomplete", historical.Disposition);
        Assert.Single(historical.Reports);
        Assert.Empty(historical.Criteria);
        Assert.False(historical.Verified);
    }
}
