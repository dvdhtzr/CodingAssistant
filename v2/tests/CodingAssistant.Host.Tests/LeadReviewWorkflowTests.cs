using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string LeadUrl(ProjectId project) => $"/api/projects/{project}/lead-reviews";

    private async Task<StartLeadReviewRequest> LeadRequestAsync(ProjectId project, string run)
    {
        var source = await ReadSourceAsync(project, run);
        return new StartLeadReviewRequest(run, source.State.SourceFingerprint());
    }

    private async Task<LeadReviewView> RunLeadAsync(ProjectId project, string run, HttpClient client)
    {
        var response = await client.PostAsJsonAsync(LeadUrl(project), await LeadRequestAsync(project, run), Token);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var admitted = (await response.Content.ReadFromJsonAsync<LeadReviewView>(cancellationToken: Token))!;
        var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(admitted.Id), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
        Assert.Equal(JobState.Succeeded, finished.State);
        return (await client.GetFromJsonAsync<LeadReviewView>(LeadUrl(project) + "/" + admitted.Id, Token))!;
    }

    [Fact]
    public async Task Lead_review_runs_through_real_job_pipeline_and_persists_exact_lease_bound_assessment()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(LeadUrl(project) + "/latest", Token)).StatusCode);

        var empty = await client.GetFromJsonAsync<JsonElement>(LeadUrl(project) + "/latest", Token);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("snapshot").ValueKind);
        var original = await ReadSourceAsync(project, run);
        var reviewed = await RunLeadAsync(project, run, client);

        Assert.Equal("Reviewed", reviewed.State);
        Assert.Equal("Approved", reviewed.Disposition);
        Assert.True(reviewed.Current);
        Assert.False(reviewed.Verified);
        Assert.False(reviewed.ExecutionEnabled);
        Assert.Equal(original.State.SourceFingerprint(), reviewed.SourceSha256);
        Assert.Equal(original.LineageSha256, reviewed.LineageSha256);
        var report = Assert.Single(reviewed.Reports);
        Assert.Equal("index.html", report.Path);
        Assert.Equal(original.State.Sources.Single().Sha256, report.SourceSha256);
        Assert.False(report.Assessment.Verified);
        Assert.True(HexId.IsValid(report.LeaseId));

        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        var lease = await context.InferenceLeases.SingleAsync(l => l.Id == report.LeaseId, Token);
        Assert.Equal(reviewed.ModelDigest, lease.ModelDigest);
        Assert.Equal(report.ResponseSha256, lease.ResponseSha256);
        Assert.Equal(reviewed.SourceSha256, lease.SourceSha256);
        Assert.Equal(reviewed.SourceSha256, (await ReadSourceAsync(project, run)).State.SourceFingerprint());

        var latest = await client.GetFromJsonAsync<JsonElement>(LeadUrl(project) + "/latest", Token);
        Assert.Equal(reviewed.Id, Field(latest.GetProperty("snapshot"), "id"));
        var other = await host.SeedProjectAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(LeadUrl(other.Id) + "/" + reviewed.Id, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(LeadUrl(other.Id) + "/" + reviewed.Id + "/cancel", null, Token)).StatusCode);
    }

    [Fact]
    public async Task Lead_review_rejects_wrong_source_and_missing_lineage_before_admission()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var request = await LeadRequestAsync(project, run);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(LeadUrl(project),
            request with { SourceSha256 = Sha256Hex.Of("other").Value }, Token)).StatusCode);
        var (unprovenProject, unprovenRun, _) = await SeedAsync(proven: false);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(LeadUrl(unprovenProject),
            await LeadRequestAsync(unprovenProject, unprovenRun), Token)).StatusCode);
        var empty = await client.GetFromJsonAsync<JsonElement>(LeadUrl(project) + "/latest", Token);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("snapshot").ValueKind);
    }

    [Fact]
    public async Task Lead_review_cancellation_is_durable_and_duplicate_admission_is_refused()
    {
        var (project, run, _) = await SeedAsync();
        var request = await LeadRequestAsync(project, run);
        var store = host.Services.GetRequiredService<ILeadReviewStore>();
        const string model = "qwen3-coder:30b";
        var digest = Sha256Hex.Of("digest:" + model).Value;
        var review = await store.AdmitAsync(project, request, model, digest, DateTimeOffset.UtcNow, Token);
        var error = await Assert.ThrowsAsync<DomainException>(() => store.AdmitAsync(project, request, model, digest,
            DateTimeOffset.UtcNow, Token));
        Assert.Equal(ErrorCode.BuildBusy, error.Error);

        using var client = host.CreateAuthenticatedClient();
        var response = await client.PostAsync(LeadUrl(project) + "/" + review.Id.Value + "/cancel", null, Token);
        response.EnsureSuccessStatusCode();
        var cancelled = (await response.Content.ReadFromJsonAsync<LeadReviewView>(cancellationToken: Token))!;
        Assert.Equal("Cancelled", cancelled.State);
        Assert.Empty(cancelled.Reports);
        var finished = await host.Services.GetRequiredService<JobRunner>().WaitAsync(review.Id, Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
        Assert.Equal(JobState.Cancelled, finished.State);
        var again = await client.PostAsync(LeadUrl(project) + "/" + review.Id.Value + "/cancel", null, Token);
        again.EnsureSuccessStatusCode();
        Assert.Equal("Cancelled", (await again.Content.ReadFromJsonAsync<LeadReviewView>(cancellationToken: Token))!.State);
    }

    [Fact]
    public async Task Lead_review_startup_interrupts_unscheduled_admission_without_replaying_it()
    {
        var (project, run, _) = await SeedAsync();
        var store = host.Services.GetRequiredService<ILeadReviewStore>();
        const string model = "qwen3-coder:30b";
        var review = await store.AdmitAsync(project, await LeadRequestAsync(project, run), model,
            Sha256Hex.Of("digest:" + model).Value, DateTimeOffset.UtcNow, Token);
        var jobs = host.Services.GetRequiredService<JobRunner>();
        await jobs.RecoverAsync(Token);
        await store.RecoverAsync(DateTimeOffset.UtcNow, Token);
        await store.RecoverAsync(DateTimeOffset.UtcNow, Token);
        var view = await store.GetAsync(project, review.Id, Token);
        Assert.Equal("Interrupted", view.State);
        Assert.Empty(view.Reports);
        Assert.False(view.Verified);
        // Interrupted is resumable, not terminal. Inspect durable state instead of awaiting completion.
        var persisted = await host.Services.GetRequiredService<IJobStore>().FindAsync(review.Id, Token);
        Assert.NotNull(persisted);
        Assert.Equal(JobState.Interrupted, persisted.State);
    }

    [Fact]
    public async Task Lead_review_history_is_not_current_after_source_lineage_changes()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var reviewed = await RunLeadAsync(project, run, client);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ModelDigest, (string?)null), Token);
        }

        var historical = await client.GetFromJsonAsync<LeadReviewView>(LeadUrl(project) + "/" + reviewed.Id, Token);
        Assert.NotNull(historical);
        Assert.Equal("Reviewed", historical.State);
        Assert.False(historical.Current);
        Assert.Equal("NotCurrentOrIncomplete", historical.Disposition);
        Assert.Single(historical.Reports);
        Assert.False(historical.Verified);
    }

    [Fact]
    public async Task Lead_review_refuses_report_without_matching_inference_lease()
    {
        var (project, run, _) = await SeedAsync();
        var store = host.Services.GetRequiredService<ILeadReviewStore>();
        const string model = "qwen3-coder:30b";
        var review = await store.AdmitAsync(project, await LeadRequestAsync(project, run), model,
            Sha256Hex.Of("digest:" + model).Value, DateTimeOffset.UtcNow, Token);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            var job = await context.Jobs.SingleAsync(j => j.Id == review.Id, Token);
            job.Admit(DateTimeOffset.UtcNow);
            job.Start(DateTimeOffset.UtcNow);
            await context.SaveChangesAsync(Token);
        }

        var source = await ReadSourceAsync(project, run);
        var file = Assert.Single(source.State.Sources);
        var candidate = new LeadReviewCandidate(file.Path, file.Sha256, new LeadReviewResult(
            new LeadFileAssessment("Approved", "No static concerns were found.", []), Sha256Hex.Of("invented").Value));
        var error = await Assert.ThrowsAsync<DomainException>(() => store.CompleteAsync(project, review.Id,
            review.BindingSha256, [candidate], DateTimeOffset.UtcNow, Token));
        Assert.Equal(ErrorCode.InferenceLeaseInterrupted, error.Error);
        Assert.Empty((await store.GetAsync(project, review.Id, Token)).Reports);
        using var client = host.CreateAuthenticatedClient();
        (await client.PostAsync(LeadUrl(project) + "/" + review.Id.Value + "/cancel", null, Token)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Lead_review_requires_an_independent_report_for_every_saved_file()
    {
        var (project, run, _) = await SeedAsync(extraFiles:
        [
            new EngineeringFileChange("app.js", "Script", "const n = 0;"),
            new EngineeringFileChange("styles.css", "Styles", "body { color: black; }"),
        ]);
        using var client = host.CreateAuthenticatedClient();
        var reviewed = await RunLeadAsync(project, run, client);
        Assert.Equal(["app.js", "index.html", "styles.css"], reviewed.Reports.Select(r => r.Path));
        Assert.Equal(3, reviewed.Reports.Select(r => r.LeaseId).Distinct(StringComparer.Ordinal).Count());
        Assert.True(reviewed.Current);
        Assert.False(reviewed.Verified);
    }

    [Fact]
    public async Task Invalid_reviewer_responses_leave_no_accepted_review()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var original = host.Chat.LeadReply;
        try
        {
            host.Chat.LeadReply = "{}";
            var response = await client.PostAsJsonAsync(LeadUrl(project), await LeadRequestAsync(project, run), Token);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var admitted = (await response.Content.ReadFromJsonAsync<LeadReviewView>(cancellationToken: Token))!;
            var job = await host.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(admitted.Id), Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
            Assert.Equal(JobState.Failed, job.State);
            var view = (await client.GetFromJsonAsync<LeadReviewView>(LeadUrl(project) + "/" + admitted.Id, Token))!;
            Assert.Equal("Failed", view.State);
            Assert.Equal(ErrorCode.ModelOutputRejected.Code, view.ErrorCode);
            Assert.Empty(view.Reports);
            Assert.False(view.Verified);
        }
        finally
        {
            host.Chat.LeadReply = original;
        }
    }
}
