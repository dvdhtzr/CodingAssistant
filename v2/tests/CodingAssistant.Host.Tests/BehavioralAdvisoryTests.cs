using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string AdvisoryReply(string verdict) => JsonSerializer.Serialize(new
    {
        verdict,
        rationale = "Independent assessment of the exact approved requirement and the mapped trusted evaluator.",
    });

    private static async Task<(ProjectId Project, string Run, BehavioralMappingApprovalView Mapping)> ApprovedAdvisoryFixtureAsync(
        TestHost local)
    {
        var fixture = new VerificationScopeTests(local);
        var (project, run, _, request) = await fixture.CoverageFixtureAsync();
        var mappings = local.Services.GetRequiredService<IBehavioralMappingStore>();
        var proposal = await mappings.PrepareAsync(project, request, Token);
        var approved = await mappings.ApproveAsync(project, new(request, proposal.Confirmation), Token);
        return (project, run, approved);
    }

    private static async Task<Job> WaitAdvisoryAsync(TestHost local, string id) =>
        await local.Services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(id), Token)
            .WaitAsync(TimeSpan.FromSeconds(30), Token);

    [Fact]
    public async Task Advisory_preserves_original_verdicts_and_requires_each_exact_owner_decision()
    {
        var driver = new MappingDriverFixture();
        var directory = Path.Combine(Path.GetTempPath(), "ca-v8-advisory-" + Guid.NewGuid().ToString("N"));
        void Register(IServiceCollection services) => services.AddSingleton<IBehavioralDriverEvidenceSource>(driver);
        ProjectId project;
        string id;
        BehavioralDiscrepancy[] discrepancies;
        try
        {
            using (var local = TestHost.Open(directory, retainDataDirectory: true, qualificationServices: Register))
            {
                var (seededProject, run, mapping) = await ApprovedAdvisoryFixtureAsync(local);
                project = seededProject;
                using var client = local.CreateAuthenticatedClient();
                using var anonymous = local.CreateClient();
                var root = $"/api/projects/{project}/behavioral-coverage";
                var startUrl = root + "/mappings/" + mapping.Id + "/advisory";
                local.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
                local.Chat.BehavioralReviewReplies.Enqueue(AdvisoryReply("NotAddressed"));
                local.Chat.BehavioralReviewReplies.Enqueue(AdvisoryReply("UnableToDetermine"));
                using var denied = await anonymous.PostAsync(startUrl, null, Token);
                Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
                using var response = await client.PostAsync(startUrl, null, Token);
                response.EnsureSuccessStatusCode();
                var started = (await response.Content.ReadFromJsonAsync<BehavioralAdvisoryAdmission>(Token))!;
                id = started.Id;
                Assert.True(started.Created);
                Assert.Equal(JobState.Succeeded, (await WaitAdvisoryAsync(local, id)).State);
                var service = local.Services.GetRequiredService<BehavioralAdvisoryService>();
                var pending = await service.GetAsync(project, id, Token);
                Assert.Equal("DiscrepancyPending", pending.State);
                Assert.True(pending.Current);
                Assert.False(pending.ReadyForCoverageIntegration);
                Assert.Equal(7, pending.Criteria.Count);
                Assert.Equal(7, local.Chat.BehavioralReviewCalls);
                Assert.Equal(7, pending.Criteria.Select(c => c.OriginalReceipt.LeaseId).Distinct().Count());
                Assert.Equal(5, pending.Criteria.Count(c => c.OriginalReceipt.Verdict == "Addressed"));
                discrepancies = pending.Criteria.Where(c => c.Discrepancy is not null).Select(c => c.Discrepancy!).ToArray();
                Assert.Equal(2, discrepancies.Length);
                Assert.All(discrepancies, item => Assert.True(Sha256Hex.IsValid(item.DiscrepancySha256)));
                Assert.Equal(mapping.Id, pending.MappingApprovalId);
                Assert.False(pending.CoverageAuthorized);
                Assert.False(pending.ExecutionEnabled);
                var replay = await service.StartAsync(project, mapping.Id, Token);
                Assert.False(replay.Created);
                Assert.Equal(id, replay.Id);
                Assert.Equal(7, local.Chat.BehavioralReviewCalls);
                var legacy = local.Services.GetRequiredService<IBehavioralReviewStore>();
                await Assert.ThrowsAsync<DomainException>(() => legacy.RequireReviewedContractAsync(project, run, JobId.Parse(id), Token));
                await Assert.ThrowsAsync<DomainException>(() => legacy.GetAsync(project, JobId.Parse(id), Token));
                var first = discrepancies[0];
                var resolve = root + "/advisory/" + id + "/discrepancies/" + first.DiscrepancySha256 + "/resolve";
                using var noConsent = await client.PostAsJsonAsync(resolve, new ResolveBehavioralDiscrepancyRequest("wrong"), Token);
                Assert.Equal(HttpStatusCode.Conflict, noConsent.StatusCode);
                using var noAuth = await anonymous.PostAsJsonAsync(resolve, new ResolveBehavioralDiscrepancyRequest(first.Confirmation), Token);
                Assert.Equal(HttpStatusCode.Unauthorized, noAuth.StatusCode);
                driver.Available = false;
                await Assert.ThrowsAsync<DomainException>(() =>
                    service.ResolveAsync(project, id, first.DiscrepancySha256, first.Confirmation, Token));
                driver.Available = true;
                using var accepted = await client.PostAsJsonAsync(resolve, new ResolveBehavioralDiscrepancyRequest(first.Confirmation), Token);
                accepted.EnsureSuccessStatusCode();
                var one = (await accepted.Content.ReadFromJsonAsync<BehavioralAdvisoryView>(Token))!;
                Assert.Equal("DiscrepancyPending", one.State);
                Assert.Single(one.Criteria, c => c.OwnerDecision is not null);
                Assert.Equal(pending.Criteria.Select(c => c.OriginalReceipt), one.Criteria.Select(c => c.OriginalReceipt));
                var other = await local.SeedProjectAsync();
                using var cross = await client.GetAsync($"/api/projects/{other.Id}/behavioral-coverage/advisory/{id}", Token);
                Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
                using var replayResponse = await client.PostAsJsonAsync(resolve, new ResolveBehavioralDiscrepancyRequest(first.Confirmation), Token);
                replayResponse.EnsureSuccessStatusCode();
                Assert.Equal(7, local.Chat.BehavioralReviewCalls);
            }

            using (var reopened = TestHost.Open(directory, retainDataDirectory: true, qualificationServices: Register))
            {
                var service = reopened.Services.GetRequiredService<BehavioralAdvisoryService>();
                var historical = await service.GetAsync(project, id, Token);
                Assert.Equal("DiscrepancyPending", historical.State);
                Assert.Single(historical.Criteria, c => c.OwnerDecision is not null);
                var second = discrepancies[1];
                var resolved = await service.ResolveAsync(project, id, second.DiscrepancySha256, second.Confirmation, Token);
                Assert.True(resolved.ReadyForCoverageIntegration);
                Assert.False(resolved.CoverageAuthorized);
                Assert.False(resolved.ExecutionEnabled);
                Assert.False(resolved.RuntimeQualified);
                Assert.False(resolved.ProductAccepted);
                Assert.Equal(historical.Criteria.Select(c => c.OriginalReceipt), resolved.Criteria.Select(c => c.OriginalReceipt));
                Assert.All(resolved.Criteria.Where(c => c.Discrepancy is not null), c =>
                {
                    Assert.NotNull(c.OwnerDecision);
                    Assert.NotEqual("Addressed", c.OriginalReceipt.Verdict);
                });
                Assert.Equal(0, reopened.Chat.BehavioralReviewCalls);
                await using var db = await reopened.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
                Assert.Equal(2, await db.ActivityEvents.CountAsync(e => e.ReferenceId == id && e.Kind == "BehavioralDiscrepancyResolved", Token));
                Assert.Empty(await db.NativePilotAdmissions.ToListAsync(Token));
                await db.InferenceLeases.Where(l => l.Id == resolved.Criteria[0].OriginalReceipt.LeaseId).ExecuteDeleteAsync(Token);
                Assert.False((await service.GetAsync(project, id, Token)).ReadyForCoverageIntegration);
                await Assert.ThrowsAsync<DomainException>(() =>
                    service.ResolveAsync(project, id, second.DiscrepancySha256, second.Confirmation, Token));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Advisory_failure_and_false_favorable_QA_cannot_override_missing_static_evidence()
    {
        using var local = new TestHost
        {
            QualificationServices = services => services.AddSingleton<IBehavioralDriverEvidenceSource>(new MappingDriverFixture()),
        };
        var fixture = new VerificationScopeTests(local);
        var (project, _, mapping) = await ApprovedAdvisoryFixtureAsync(local);
        var service = local.Services.GetRequiredService<BehavioralAdvisoryService>();
        local.Chat.BehavioralReviewReply = "not json";
        var admission = await service.StartAsync(project, mapping.Id, Token);
        Assert.Equal(JobState.Failed, (await WaitAdvisoryAsync(local, admission.Id)).State);
        var failed = await service.GetAsync(project, admission.Id, Token);
        Assert.False(failed.ReadyForCoverageIntegration);
        Assert.Empty(failed.Criteria);
        Assert.Equal(1, local.Chat.BehavioralReviewCalls);
        var replay = await service.StartAsync(project, mapping.Id, Token);
        Assert.False(replay.Created);
        Assert.Equal(admission.Id, replay.Id);
        Assert.Equal(1, local.Chat.BehavioralReviewCalls);
        var bogus = new string('a', 64);
        await Assert.ThrowsAsync<DomainException>(() => service.ResolveAsync(project, admission.Id, bogus,
            "ACCEPT MATCHED EVIDENCE " + bogus, Token));

        var (negativeProject, run, _) = await fixture.SeedAsync(outline: UncoveredCalculatorOutline);
        var source = await fixture.ReadSourceAsync(negativeProject, run);
        var review = new BehavioralReviewRequest(run, source.State.SourceFingerprint(), source.LineageSha256,
            [new("export:1", EvaluationCases)]);
        var unsupported = new BehavioralCoveragePreviewRequest(review,
            [new("export:1", EvaluationCases.Select(name => new BehavioralCaseObligations(name, null)).ToArray())]);
        var mappings = local.Services.GetRequiredService<IBehavioralMappingStore>();
        await Assert.ThrowsAsync<DomainException>(() => mappings.PrepareAsync(negativeProject, unsupported, Token));
        // Even a real receipt-bound legacy favorable verdict cannot create a typed mapping or advisory approval.
        local.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
        var legacy = local.Services.GetRequiredService<BehavioralReviewService>();
        var old = await legacy.StartAsync(negativeProject, review, Token);
        Assert.Equal(JobState.Succeeded, (await WaitAdvisoryAsync(local, old.Id)).State);
        Assert.Equal("Reviewed", (await legacy.GetAsync(negativeProject, old.Id, Token)).State);
        await Assert.ThrowsAsync<DomainException>(() => service.GetAsync(negativeProject, old.Id, Token));
        await Assert.ThrowsAsync<DomainException>(() => service.StartAsync(negativeProject, bogus, Token));
        await Assert.ThrowsAsync<DomainException>(() => service.StartAsync(negativeProject, mapping.Id, Token));
        await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Empty(await db.ActivityEvents.Where(e => e.ProjectId == negativeProject &&
            e.Kind == "BehavioralDiscrepancyResolved").ToListAsync(Token));
    }

    [Fact]
    public async Task Late_advisory_reply_after_mapping_revocation_never_commits_authority()
    {
        using var local = new TestHost
        {
            QualificationServices = services => services.AddSingleton<IBehavioralDriverEvidenceSource>(new MappingDriverFixture()),
        };
        var (project, _, mapping) = await ApprovedAdvisoryFixtureAsync(local);
        var gate = new ScriptedChat.ReplyGate();
        local.Chat.BehavioralReviewGate = gate;
        local.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
        var service = local.Services.GetRequiredService<BehavioralAdvisoryService>();
        var admission = await service.StartAsync(project, mapping.Id, Token);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            var mappings = local.Services.GetRequiredService<IBehavioralMappingStore>();
            Assert.Equal("Revoked", (await mappings.RevokeAsync(project, mapping.Id,
                "REVOKE COVERAGE MAPPING " + mapping.Id, Token)).State);
        }
        finally
        {
            gate.Release.TrySetResult();
        }

        Assert.Equal(JobState.Failed, (await WaitAdvisoryAsync(local, admission.Id)).State);
        var stopped = await service.GetAsync(project, admission.Id, Token);
        Assert.False(stopped.ReadyForCoverageIntegration);
        Assert.Empty(stopped.Criteria);
        Assert.Equal(1, local.Chat.BehavioralReviewCalls);
        await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Empty(await db.ActivityEvents.Where(e => e.ReferenceId == admission.Id &&
            (e.Kind == "BehavioralCriterionReviewed" || e.Kind == "BehavioralDiscrepancyResolved")).ToListAsync(Token));
    }

    [Fact]
    public async Task Delayed_discrepancy_decision_cannot_override_mapping_revocation()
    {
        var driver = new MappingDriverFixture();
        using var local = new TestHost
        {
            QualificationServices = services => services.AddSingleton<IBehavioralDriverEvidenceSource>(driver),
        };
        var (project, _, mapping) = await ApprovedAdvisoryFixtureAsync(local);
        var service = local.Services.GetRequiredService<BehavioralAdvisoryService>();
        local.Chat.BehavioralReviewReply = AdvisoryReply("NotAddressed");
        var admission = await service.StartAsync(project, mapping.Id, Token);
        Assert.Equal(JobState.Succeeded, (await WaitAdvisoryAsync(local, admission.Id)).State);
        var pending = await service.GetAsync(project, admission.Id, Token);
        var discrepancy = pending.Criteria[0].Discrepancy!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BeforeReturn = async cancellation =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellation);
        };
        var decision = service.ResolveAsync(project, admission.Id, discrepancy.DiscrepancySha256, discrepancy.Confirmation, Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            var mappings = local.Services.GetRequiredService<IBehavioralMappingStore>();
            await mappings.RevokeAsync(project, mapping.Id, "REVOKE COVERAGE MAPPING " + mapping.Id, Token);
        }
        finally
        {
            release.TrySetResult();
        }

        await Assert.ThrowsAsync<DomainException>(() => decision);
        Assert.False((await service.GetAsync(project, admission.Id, Token)).ReadyForCoverageIntegration);
        await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Empty(await db.ActivityEvents.Where(e => e.ReferenceId == admission.Id &&
            e.Kind == "BehavioralDiscrepancyResolved").ToListAsync(Token));
        Assert.Equal(7, await db.ActivityEvents.CountAsync(e => e.ReferenceId == admission.Id &&
            e.Kind == "BehavioralCriterionReviewed", Token));
    }

    [Fact]
    public async Task All_addressed_advisory_still_refuses_legacy_native_authority_and_stale_mapping()
    {
        var driver = new MappingDriverFixture();
        using var local = new TestHost
        {
            QualificationServices = services => services.AddSingleton<IBehavioralDriverEvidenceSource>(driver),
        };
        var (project, run, mapping) = await ApprovedAdvisoryFixtureAsync(local);
        var service = local.Services.GetRequiredService<BehavioralAdvisoryService>();
        local.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
        var admission = await service.StartAsync(project, mapping.Id, Token);
        Assert.Equal(JobState.Succeeded, (await WaitAdvisoryAsync(local, admission.Id)).State);
        var result = await service.GetAsync(project, admission.Id, Token);
        Assert.True(result.ReadyForCoverageIntegration);
        Assert.All(result.Criteria, c =>
        {
            Assert.Equal("Addressed", c.OriginalReceipt.Verdict);
            Assert.Null(c.Discrepancy);
            Assert.Null(c.OwnerDecision);
        });
        Assert.False(result.CoverageAuthorized);
        var legacy = local.Services.GetRequiredService<IBehavioralReviewStore>();
        await Assert.ThrowsAsync<DomainException>(() => legacy.RequireReviewedContractAsync(project, run, JobId.Parse(admission.Id), Token));
        driver.Evidence = Sha256Hex.Of("changed driver").Value;
        Assert.False((await service.GetAsync(project, admission.Id, Token)).ReadyForCoverageIntegration);
        driver.Evidence = mapping.Binding.Driver.EvidenceSha256;
        Assert.True((await service.GetAsync(project, admission.Id, Token)).ReadyForCoverageIntegration);
        var mappings = local.Services.GetRequiredService<IBehavioralMappingStore>();
        await mappings.RevokeAsync(project, mapping.Id, "REVOKE COVERAGE MAPPING " + mapping.Id, Token);
        Assert.False((await service.GetAsync(project, admission.Id, Token)).ReadyForCoverageIntegration);
    }
}
