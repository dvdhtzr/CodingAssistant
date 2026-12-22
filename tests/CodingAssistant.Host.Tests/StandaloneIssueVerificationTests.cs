using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class StandaloneIssueVerificationTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Standalone_issue_verification_pins_original_occurrence_and_current_candidate_without_closing_issue(bool excerptPresent)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var proposal = await ClassifiedProposalAsync(project, run, client);
        var issue = Assert.Single((await host.Services.GetRequiredService<IRepairProposalStore>()
            .IssuesAsync(project, run, Token)).Issues).Issue;
        var originalEngineer = host.Chat.EngineerReply;
        var originalRecheck = host.Chat.LineageRecheckReply;
        try
        {
            host.Chat.EngineerReply = excerptPresent ? ScopedRepairReply : LineageRepairReply;
            host.Chat.LineageRecheckReply = """
                {"verdict":"Addressed","rationale":"The exact original source construct is absent in the candidate."}
                """;
            var cycle = await AdmitRepairAsync(project, client, RepairRequest(proposal, "index.html"));
            var jobs = host.Services.GetRequiredService<JobRunner>();
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(Field(cycle, "id")), Token)
                .WaitAsync(TestLimits.Stuck, Token)).State);
            var candidateId = Field(cycle, "runId");
            var candidate = await ReadSourceAsync(project, candidateId);
            var request = new VerifyIssueRequest(issue.Id, run, IssueDispositionState.ReferencesDigest(issue),
                candidateId, candidate.State.SourceFingerprint(), candidate.LineageSha256);
            var url = $"/api/projects/{project}/engineering-issues";
            using var invalid = await client.PostAsJsonAsync(url + "/verify", request with { CandidateSourceSha256 = new string('a', 64) }, Token);
            Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
            var calls = host.Chat.LineageRecheckCalls;
            using var admitted = await client.PostAsJsonAsync(url + "/verify", request, Token);
            admitted.EnsureSuccessStatusCode();
            var result = (await admitted.Content.ReadFromJsonAsync<IssueVerificationView>(Token))!;
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(result.Id), Token)
                .WaitAsync(TestLimits.Stuck, Token)).State);
            var read = (await client.GetFromJsonAsync<IssueVerificationView>(url + "/verifications/" + result.Id, Token))!;
            Assert.True(read.Current);
            Assert.False(read.Verified);
            Assert.False(read.ExecutionEnabled);
            Assert.False(read.IssueClosed);
            Assert.NotNull(read.Receipt);
            Assert.Equal(excerptPresent ? "NotAddressed" : "Addressed", read.Receipt.Verdict);
            Assert.Equal(calls + (excerptPresent ? 0 : 1), host.Chat.LineageRecheckCalls);
            Assert.Equal("Open", Assert.Single((await host.Services.GetRequiredService<IRepairProposalStore>()
                .IssuesAsync(project, run, Token)).Issues).Issue.State);
            using var replay = await client.PostAsJsonAsync(url + "/verify", request, Token);
            replay.EnsureSuccessStatusCode();
            Assert.Equal(read.Id, (await replay.Content.ReadFromJsonAsync<IssueVerificationView>(Token))!.Id);
            var other = await host.SeedProjectAsync();
            using var anonymous = host.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url + "/verifications/" + result.Id, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
                $"/api/projects/{other.Id}/engineering-issues/verifications/{result.Id}", Token)).StatusCode);

            if (read.Receipt.LeaseId is { } lease)
            {
                await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
                await db.InferenceLeases.Where(l => l.Id == lease).ExecuteDeleteAsync(Token);
                var damaged = (await client.GetFromJsonAsync<IssueVerificationView>(url + "/verifications/" + result.Id, Token))!;
                Assert.False(damaged.Current);
                Assert.Null(damaged.Receipt);
            }
        }
        finally
        {
            host.Chat.EngineerReply = originalEngineer;
            host.Chat.LineageRecheckReply = originalRecheck;
        }
    }
}
