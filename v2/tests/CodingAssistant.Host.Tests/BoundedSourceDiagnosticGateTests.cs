using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task Bounded_source_gate_requires_exact_current_diagnostic_before_coverage()
    {
        var outline = QualifiedCalculatorOutline with
        {
            TestStrategy = [.. QualifiedCalculatorOutline.TestStrategy, BoundedSourceDiagnostic.Marker],
        };
        var (project, run, _) = await SeedAsync(outline: outline);
        var source = await ReadSourceAsync(project, run);
        Assert.True(BoundedSourceDiagnostic.Required(source));
        Assert.False(source.SourceDiagnosticCurrent);
        var mappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var review = new BehavioralReviewRequest(run, source.State.SourceFingerprint(), source.LineageSha256, mappings);
        var inspector = host.Services.GetRequiredService<IBehavioralContractInspector>();
        Assert.Throws<DomainException>(() => inspector.Capture(source, review));

        // Synthetic receipt for the model-free persistence/gate control only. The actual
        // owner-local writer is called only after the pinned Node diagnostic succeeds.
        var hash = new string('a', 64);
        var receipt = new BoundedSourceDiagnosticReceipt(BoundedSourceDiagnostic.Version, project.Value, run,
            source.State.SourceFingerprint(), source.LineageSha256!, source.State.Run.PlanSha256,
            source.State.Run.SpecificationSha256, source.State.Run.ArchitectureSha256,
            BoundedSourceDiagnostic.CriteriaSha256(source), hash, hash, hash, hash, "NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS");
        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync(Token))
        {
            await Assert.ThrowsAsync<DomainException>(() => EfBoundedSourceDiagnosticEvidence.RecordAsync(db, project,
                receipt with { Disposition = "SOURCE_REVIEW_REQUIRED" }, Token));
        }

        await using (var db = await contexts.CreateDbContextAsync(Token))
        {
            await Assert.ThrowsAsync<DomainException>(() => EfBoundedSourceDiagnosticEvidence.RecordAsync(db, project,
                receipt with { SourceSha256 = new string('b', 64) }, Token));
        }

        await using (var db = await contexts.CreateDbContextAsync(Token))
        {
            await EfBoundedSourceDiagnosticEvidence.RecordAsync(db, project, receipt, Token);
        }

        var current = await ReadSourceAsync(project, run);
        Assert.True(current.SourceDiagnosticCurrent);
        Assert.Equal(7, inspector.Capture(current, review).Criteria.Count);
        await using (var db = await contexts.CreateDbContextAsync(Token))
        {
            await Assert.ThrowsAsync<DomainException>(() => EfBoundedSourceDiagnosticEvidence.RecordAsync(db, project, receipt, Token));
        }

        await using (var db = await contexts.CreateDbContextAsync(Token))
        {
            await db.ActivityEvents.Where(row => row.ProjectId == project && row.Kind == "BoundedSourceDiagnosticRecorded")
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.PayloadJson, "{}"), Token);
        }

        var tampered = await ReadSourceAsync(project, run);
        Assert.False(tampered.SourceDiagnosticCurrent);
        Assert.Throws<DomainException>(() => inspector.Capture(tampered, review));
    }
}
