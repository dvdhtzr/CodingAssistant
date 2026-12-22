using System.Text.Json;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

// Exercise existing real Host workflows with AO4 enabled, retaining their original
// authorization, independent review, persistence and non-execution assertions.
public sealed class Ao4WorkflowMatrixTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static TestHost NewHost() => new() { ObservatoryEnabled = true, RoleObservationEnabled = true };

    [Fact]
    public async Task Planning_and_source_workflows_have_role_specific_observations()
    {
        using var host = NewHost();
        await new EngineeringEndpointTests(host).Approved_plan_becomes_saved_unverified_source_with_ledger_and_messages();
        foreach (var operation in new[] { "ProductOwnerInterview", "ProductOwnerSpecification", "SolutionArchitectRecommendation", "TechnicalLeadPlan", "SoftwareEngineerImplementation" })
        {
            await Ao4MatrixEvidence.RequireAsync(host, operation, "CandidateAccepted", Token);
        }
    }

    [Fact]
    public async Task Draft_and_preview_workflows_have_distinct_observations()
    {
        using var host = NewHost();
        var tests = new DraftEndpointTests(host);
        await tests.Approved_spec_and_architecture_become_a_downloadable_draft();
        await tests.A_malformed_manifest_gets_exactly_one_correction();
        await tests.Html_preview_is_one_validated_static_page_from_an_allowed_model();
        await Ao4MatrixEvidence.RequireAsync(host, "DraftManifest", "CandidateAccepted", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "DraftManifest", "InvocationStopped", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "DraftFile", "CandidateAccepted", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "HtmlPreview", "CandidateAccepted", Token);
    }

    [Fact]
    public async Task Work_plan_reorganization_preserves_success_and_rejection()
    {
        using var host = NewHost();
        var tests = new WorkPlanEndpointTests(host);
        await tests.Technical_lead_proposal_is_applied_as_one_revision_and_read_back();
        await tests.Technical_lead_reply_that_stays_malformed_is_refused_as_model_output_and_writes_nothing();
        await Ao4MatrixEvidence.RequireAsync(host, "TechnicalLeadReorganization", "CandidateAccepted", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "TechnicalLeadReorganization", "InvocationStopped", Token);
    }

    [Fact]
    public async Task Independent_review_and_repair_have_separate_observations()
    {
        using var host = NewHost();
        await new QaReviewWorkflowTests(host).Qa_and_Lead_share_the_ledger_but_cannot_read_or_cancel_each_others_reviews();
        await new RepairCycleWorkflowTests(host).Lead_finding_is_repaired_rechecked_addressed_and_then_closed_by_the_owner();
        await new RepairCycleWorkflowTests(host).Repair_output_outside_authorized_scope_fails_safely_without_saving_source_or_becoming_reviewable();
        await new StagedRepairWorkflowTests(host).Staged_repair_keeps_first_stage_private_and_commits_all_or_none("success");
        await new StagedRepairWorkflowTests(host).Staged_repair_keeps_first_stage_private_and_commits_all_or_none("rollback");
        await new StagedRepairWorkflowTests(host).Staged_repair_keeps_first_stage_private_and_commits_all_or_none("cancel");
        await Ao4MatrixEvidence.RequireAsync(host, "LeadFileReview", "CandidateAccepted", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "QaFileReview", "CandidateAccepted", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "SoftwareEngineerRepair", "CandidateAccepted", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "SoftwareEngineerRepair", "InvocationStopped", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "RepairRecheck", "CandidateAccepted", Token);
    }

    [Fact]
    public async Task Delegated_decisions_and_triage_record_validated_candidate_acceptances()
    {
        using var host = NewHost();
        await new CollaborationDecisionWorkflowTests(host).Technical_lead_job_commits_one_exact_lease_bound_message_and_dispatches_independent_lead_review();
        await new CollaborationDecisionWorkflowTests(host).Technical_lead_malformed_decisions_end_in_a_recorded_host_choice_after_three_attempts();
        await new DelegatedTriageWorkflowTests(host).Technical_lead_triage_appends_exact_receipt_and_adaptive_plan_without_repair_or_plan_approval();
        await Ao4MatrixEvidence.RequireAsync(host, "TechnicalLeadCommunication", "CandidateAccepted", Token);
        await Ao4MatrixEvidence.RequireAsync(host, "TechnicalLeadDelegatedTriage", "CandidateAccepted", Token);
    }

    [Fact]
    public async Task Observer_storage_failure_leaves_the_real_host_workflow_authoritative()
    {
        using var host = NewHost();
        await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER ao4_fixture_reject_optional_observations BEFORE INSERT ON activity_events
                WHEN NEW.kind = 'ObservatoryInvocationObserved'
                    AND json_extract(NEW.payload_json, '$.stage') = 'RoundStarted'
                BEGIN SELECT RAISE(ABORT, 'AO4 optional observation failure'); END;
                """, Token);
        }

        await new EngineeringEndpointTests(host).Approved_plan_becomes_saved_unverified_source_with_ledger_and_messages();
        await using var check = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Empty(await check.ActivityEvents.Where(e => e.Kind == "ObservatoryInvocationObserved").ToListAsync(Token));
        Assert.NotEmpty(await check.EngineeringSourceProvenance.ToListAsync(Token));
        Assert.Empty(await check.NativePilotAttempts.ToListAsync(Token));
    }

    [Fact]
    public async Task Owner_cancellation_restart_and_revocation_retain_authority_boundaries()
    {
        using (var host = NewHost())
        {
            await new RepairCycleWorkflowTests(host).Owner_cancel_before_a_late_repair_reply_refuses_the_save_and_leaves_parent_and_child_unchanged();
        }

        using (var host = NewHost())
        {
            await new RepairCycleWorkflowTests(host).Restart_interrupts_an_inflight_repair_and_a_late_reply_neither_replays_inference_nor_saves_source();
        }

        using (var host = NewHost())
        {
            await new LineageRepairWorkflowTests(host).Revoked_lineage_rejects_late_recheck_without_refund_or_continuation();
        }

        using (var host = NewHost())
        {
            await new LineageRepairWorkflowTests(host).Revoked_lineage_refuses_late_source_commit_without_refunding_admission();
        }
    }

    [Fact]
    public async Task Lineage_and_issue_rechecks_and_behavioral_assessment_are_distinct()
    {
        using var host = NewHost();
        await new LineageRepairWorkflowTests(host).Lineage_repair_consumes_once_and_automatically_rechecks_exact_child("Addressed", 8, "StaticConcernsAddressed");
        await new LineageRepairWorkflowTests(host).Lineage_repair_consumes_once_and_automatically_rechecks_exact_child("NotAddressed", 8, "Ready");
        await new StandaloneIssueVerificationTests(host).Standalone_issue_verification_pins_original_occurrence_and_current_candidate_without_closing_issue(false);
        await new BehavioralContractAcceptanceTests(host).Behavioral_review_requires_real_role_receipts_for_exact_evaluator_and_never_authorizes_execution("Addressed", "Reviewed");
        await Ao4MatrixEvidence.RequireAsync(host, "LineageRecheck", "TransportReturned", Token, missingLeaseAllowed: true);
        // The existing issue/behavioral fixtures deliberately delete a receipt to
        // prove that its authoritative readback fails closed.
        await Ao4MatrixEvidence.RequireAsync(host, "IssueVerification", "TransportReturned", Token, missingLeaseAllowed: true);
        await Ao4MatrixEvidence.RequireAsync(host, "BehavioralContractReview", "TransportReturned", Token, missingLeaseAllowed: true);
    }
}

internal static class Ao4MatrixEvidence
{
    internal static async Task RequireAsync(TestHost host, string operation, string terminal, CancellationToken cancellation,
        bool missingLeaseAllowed = false, bool requireProvider = false)
    {
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellation);
        var rows = await db.ActivityEvents.AsNoTracking().Where(r => r.Kind == "ObservatoryInvocationObserved")
            .OrderBy(r => r.Sequence).ToListAsync(cancellation);
        var projected = rows.Select(row => (Row: row, Payload: JsonSerializer.Deserialize<JsonElement>(row.PayloadJson)))
            .Where(x => x.Payload.TryGetProperty("operation", out var op) && op.GetProperty("id").GetString() == operation).ToArray();
        var groups = projected.GroupBy(x => x.Row.ReferenceId).Where(g => g.Any(x => Stage(x.Payload) == terminal)).ToArray();
        Assert.NotEmpty(groups);
        var evidence = new List<object>();
        foreach (var group in groups)
        {
            var steps = group.ToArray();
            var first = steps[0];
            Assert.Equal("InvocationStarted", Stage(first.Payload));
            Assert.Equal(terminal, Stage(steps[^1].Payload));
            var identity = first.Payload.GetProperty("operation");
            foreach (var step in steps)
            {
                Assert.Equal(ActivityOrigin.HostObservation, step.Row.Origin);
                Assert.Equal(first.Row.ProjectId, step.Row.ProjectId);
                Assert.Equal(first.Row.Actor, step.Row.Actor);
                Assert.Equal(first.Row.Model, step.Row.Model);
                Assert.Equal(first.Row.SourceSha256, step.Row.SourceSha256);
                Assert.Equal(identity.GetRawText(), step.Payload.GetProperty("operation").GetRawText());
            }

            if (operation != "SoftwareEngineerImplementation")
            {
                foreach (var round in steps.Where(x => Stage(x.Payload) == "RoundStarted"))
                {
                    var categories = round.Payload.GetProperty("roleContext").EnumerateArray().ToArray();
                    Assert.Equal(round.Payload.GetProperty("hostMessageCount").GetInt32(), categories.Length);
                    Assert.All(categories, category => Assert.True(category.GetString()?.Length is > 0 and <= 64));
                }
            }

            var links = steps.Where(x => Stage(x.Payload) == "LeaseLinked").ToArray();
            Assert.NotEmpty(links);
            foreach (var link in links)
            {
                var leaseId = link.Payload.GetProperty("leaseId").GetString();
                Assert.True(HexId.IsValid(leaseId));
                var lease = await db.InferenceLeases.AsNoTracking().SingleOrDefaultAsync(l =>
                    l.ProjectId == link.Row.ProjectId && l.Id == leaseId, cancellation);
                if (lease is null && missingLeaseAllowed)
                {
                    continue;
                }

                Assert.NotNull(lease);
                Assert.Equal(lease.Role.ToString(), link.Row.Actor.ToString());
                Assert.Equal(lease.Model, link.Row.Model);
                Assert.Equal(lease.SourceSha256, link.Row.SourceSha256);
                Assert.Equal(Sha256Hex.Of(lease.ReferenceId).Value, identity.GetProperty("referenceSha256").GetString());
                if (requireProvider)
                {
                    Assert.Single(steps, x => Stage(x.Payload) == "ProviderObserved" &&
                        x.Payload.GetProperty("leaseId").GetString() == leaseId &&
                        x.Payload.GetProperty("round").GetInt32() == link.Payload.GetProperty("round").GetInt32());
                }
            }

            if (identity.GetProperty("path").GetString() == "DirectRound")
            {
                Assert.DoesNotContain(steps, x => Stage(x.Payload) == "CandidateAccepted");
            }

            evidence.Add(new
            {
                invocationId = group.Key,
                role = first.Row.Actor.ToString(),
                path = identity.GetProperty("path").GetString(),
                stages = steps.Select(step => Stage(step.Payload)).ToArray(),
                linkedLeases = links.Length,
                firstSequence = first.Row.Sequence,
                lastSequence = steps[^1].Row.Sequence,
            });
        }

        if (Environment.GetEnvironmentVariable("CA_AO4_MATRIX_DIRECTORY") is { Length: > 0 } directory)
        {
            var file = Path.Combine(directory, operation + "-" + Guid.NewGuid().ToString("N") + ".json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new
            {
                classification = "MODEL_FREE_AO4_HOST_OPERATION",
                operation,
                terminal,
                deliberateMissingLeaseControl = missingLeaseAllowed,
                requireProvider,
                evidence,
            }), cancellation);
        }
    }

    private static string? Stage(JsonElement payload) => payload.GetProperty("stage").GetString();
}
