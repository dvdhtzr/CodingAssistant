using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class Ao4ArtifactAcceptanceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static TestHost Host() => new() { ObservatoryEnabled = true, RoleObservationEnabled = true };

    [Fact]
    public async Task Planning_receipts_join_all_saved_artifacts_and_handoffs()
    {
        using var host = Host();
        await new EngineeringEndpointTests(host).Approved_plan_becomes_saved_unverified_source_with_ledger_and_messages();
        await RequireAsync(host, "ProductOwnerInterview", 2, []);
        await RequireAsync(host, "ProductOwnerSpecification", 1, ["SpecificationHandoff"]);
        await RequireAsync(host, "SolutionArchitectRecommendation", 2, ["ArchitectureProposalSaved"]);
        await RequireAsync(host, "TechnicalLeadPlan", 1, ["PlanProposed", "PlanApproved"]);
    }

    [Fact]
    public async Task Draft_and_preview_receipts_exclude_rejected_manifests()
    {
        using var host = Host();
        var tests = new DraftEndpointTests(host);
        await tests.Approved_spec_and_architecture_become_a_downloadable_draft();
        await tests.A_malformed_manifest_gets_exactly_one_correction();
        await tests.Html_preview_is_one_validated_static_page_from_an_allowed_model();
        await RequireAsync(host, "DraftManifest", 2, []);
        await RequireAsync(host, "DraftFile", 4, []);
        await RequireAsync(host, "HtmlPreview", 1, []);
    }

    [Fact]
    public async Task Work_plan_receipt_excludes_rejected_reorganizations()
    {
        using var host = Host();
        var tests = new WorkPlanEndpointTests(host);
        await tests.Technical_lead_proposal_is_applied_as_one_revision_and_read_back();
        await tests.Technical_lead_reply_that_stays_malformed_is_refused_as_model_output_and_writes_nothing();
        await RequireAsync(host, "TechnicalLeadReorganization", 1, ["WorkPlanRevised"]);
    }

    [Fact]
    public async Task Receipt_write_failure_does_not_rollback_authoritative_saves()
    {
        using var host = Host();
        await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER ao4_reject_artifact_receipt BEFORE INSERT ON activity_events
                WHEN NEW.kind = 'ObservatoryArtifactSaved'
                BEGIN SELECT RAISE(ABORT, 'AO4 optional artifact receipt failure'); END;
                """, Token);
        }

        await new EngineeringEndpointTests(host).Approved_plan_becomes_saved_unverified_source_with_ledger_and_messages();
        await using var check = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Empty(await check.ActivityEvents.Where(e => e.Kind == "ObservatoryArtifactSaved").ToListAsync(Token));
        Assert.NotEmpty(await check.ActivityEvents.Where(e => e.Kind == "ObservatoryInvocationObserved").ToListAsync(Token));
        Assert.NotEmpty(await check.Specifications.ToListAsync(Token));
        Assert.NotEmpty(await check.ImplementationPlans.ToListAsync(Token));
        Assert.NotEmpty(await check.EngineeringSourceProvenance.ToListAsync(Token));
        Assert.Empty(await check.NativePilotAttempts.ToListAsync(Token));
    }

    private static async Task RequireAsync(TestHost host, string operation, int expectedCount, string[] expectedHandoffs)
    {
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var all = await db.ActivityEvents.AsNoTracking().Where(e => e.Kind == "ObservatoryArtifactSaved")
            .OrderBy(e => e.Sequence).ToListAsync(Token);
        var receipts = all.Select(row => (Row: row, Payload: JsonSerializer.Deserialize<JsonElement>(row.PayloadJson)))
            .Where(x => x.Payload.GetProperty("operation").GetString() == operation).ToArray();
        Assert.Equal(expectedCount, receipts.Length);
        var reader = host.Services.GetRequiredService<IObservatoryArtifactReader>();
        var evidence = new List<ObservatoryArtifactReceipt>();
        foreach (var (row, payload) in receipts)
        {
            var invocation = payload.GetProperty("invocationId").GetString()!;
            var actual = await reader.ReadAsync(row.ProjectId, invocation, row.ReferenceId!, Token);
            Assert.NotNull(actual);
            Assert.Equal(operation, actual.Operation);
            Assert.Equal(row.Sequence, actual.EvidenceSequence);
            Assert.Equal(expectedHandoffs, actual.Handoffs.Select(h => h.Kind));
            Assert.Equal(operation == "DraftManifest" ? "PersistedManifestDecision" : "PersistedArtifact", actual.Status);
            evidence.Add(actual);
        }

        Assert.Equal(expectedCount, evidence.Select(x => x.LeaseId).Distinct().Count());
        var invocations = await db.ActivityEvents.AsNoTracking().Where(e => e.Kind == "ObservatoryInvocationObserved")
            .ToListAsync(Token);
        var stopped = invocations.Select(row => (Row: row, Payload: JsonSerializer.Deserialize<JsonElement>(row.PayloadJson)))
            .Where(x => x.Payload.GetProperty("operation").GetProperty("id").GetString() == operation &&
                x.Payload.GetProperty("stage").GetString() is "InvocationStopped" or "InvocationCancelled")
            .Select(x => x.Row.ReferenceId).ToHashSet();
        Assert.DoesNotContain(evidence, receipt => stopped.Contains(receipt.InvocationId));
        if (Environment.GetEnvironmentVariable("CA_AO4_MATRIX_DIRECTORY") is { Length: > 0 } directory)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, operation + "-artifact-" + Guid.NewGuid().ToString("N") + ".json"),
                JsonSerializer.Serialize(new
                {
                    classification = "MODEL_FREE_AO4_ORDINARY_ARTIFACT",
                    operation,
                    expectedCount,
                    expectedHandoffs,
                    evidence,
                }), Token);
        }
    }
}
