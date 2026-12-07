using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed class MappingDriverFixture : IBehavioralDriverEvidenceSource
    {
        internal bool Available { get; set; } = true;
        internal string Evidence { get; set; } = Sha256Hex.Of("fixture driver evidence").Value;
        internal bool RestartQualified { get; set; } = true;

        internal Func<CancellationToken, Task>? BeforeReturn { get; set; }

        public async Task<BehavioralDriverSnapshot> CaptureAsync(AppDbContext context, string evaluatorSha256, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Available)
            {
                throw new DomainException(ErrorCode.EvaluationBinderProvenanceRequired);
            }

            var binding = new BehavioralDriverBinding("trusted-calculation-driver-binding-v1", evaluatorSha256, Evidence,
                RestartQualified ? ["FreshIsolatedSession", "NewBrowserProcessSamePrivateProfile"] : ["FreshIsolatedSession"]);
            if (BeforeReturn is { } pause)
            {
                await pause(cancellation);
            }

            return new BehavioralDriverSnapshot(binding, _ =>
            {
                if (!Available || Evidence != binding.EvidenceSha256)
                {
                    throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
                }
            }, () => { });
        }
    }

    [Fact]
    public async Task Owner_mapping_approval_is_exact_durable_revocable_and_never_coverage_authority()
    {
        var driver = new MappingDriverFixture();
        var directory = Path.Combine(Path.GetTempPath(), "ca-v8-mapping-" + Guid.NewGuid().ToString("N"));
        void Register(IServiceCollection services) => services.AddSingleton<IBehavioralDriverEvidenceSource>(driver);
        ProjectId project;
        string id;
        try
        {
            using (var local = TestHost.Open(directory, retainDataDirectory: true, qualificationServices: Register))
            {
                var fixture = new VerificationScopeTests(local);
                var (seededProject, _, _, request) = await fixture.CoverageFixtureAsync();
                project = seededProject;
                using var client = local.CreateAuthenticatedClient();
                using var anonymous = local.CreateClient();
                var url = $"/api/projects/{project}/behavioral-coverage";
                var store = local.Services.GetRequiredService<IBehavioralMappingStore>();
                var proposal = await store.PrepareAsync(project, request, Token);
                id = proposal.ApprovalSha256;
                Assert.True(proposal.Preview.StaticSequencesMatch);
                Assert.False(proposal.CoverageAuthorized);
                Assert.False(proposal.Preview.MappingApproved);
                Assert.Equal(id, (await store.PrepareAsync(project, request, Token)).ApprovalSha256);
                await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
                Assert.Empty(await db.ActivityEvents.Where(e => e.ReferenceId == id).ToListAsync(Token));
                var approve = new BehavioralMappingApprovalRequest(request, proposal.Confirmation);
                using var denied = await anonymous.PostAsJsonAsync(url + "/mappings", approve, Token);
                Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
                await Assert.ThrowsAsync<DomainException>(() => store.ApproveAsync(project, approve with { Confirmation = "wrong" }, Token));
                driver.Evidence = Sha256Hex.Of("changed driver evidence").Value;
                await Assert.ThrowsAsync<DomainException>(() => store.ApproveAsync(project, approve, Token));
                driver.Evidence = proposal.Binding.Driver.EvidenceSha256;
                driver.RestartQualified = false;
                await Assert.ThrowsAsync<DomainException>(() => store.ApproveAsync(project, approve, Token));
                driver.RestartQualified = true;
                driver.Available = false;
                await Assert.ThrowsAsync<DomainException>(() => store.ApproveAsync(project, approve, Token));
                driver.Available = true;
                var competing = await Task.WhenAll(store.ApproveAsync(project, approve, Token), store.ApproveAsync(project, approve, Token));
                Assert.All(competing, item => Assert.Equal(id, item.Id));
                using var response = await client.PostAsJsonAsync(url + "/mappings", approve, Token);
                response.EnsureSuccessStatusCode();
                var saved = (await response.Content.ReadFromJsonAsync<BehavioralMappingApprovalView>(Token))!;
                Assert.True(saved.MappingApproved);
                Assert.False(saved.CoverageAuthorized);
                Assert.False(saved.ExecutionEnabled);
                Assert.False(saved.RuntimeQualified);
                Assert.False(saved.ProductAccepted);
                Assert.Equal(proposal.Preview.PreviewSha256, saved.Preview!.PreviewSha256);
                Assert.Equal(7, saved.Criteria.Count);
                var readback = await client.GetFromJsonAsync<BehavioralMappingApprovalView>(url + "/mappings/" + id, Token);
                Assert.True(readback!.MappingApproved);
                Assert.Equal(saved.Preview!.PreviewSha256, readback.Preview!.PreviewSha256);
                var rows = await db.ActivityEvents.Where(e => e.ReferenceId == id).ToListAsync(Token);
                Assert.Equal(8, rows.Count);
                Assert.All(rows, row => Assert.DoesNotContain("After 8+2", row.PayloadJson, StringComparison.Ordinal));
                Assert.Empty(await db.NativePilotAdmissions.ToListAsync(Token));
                var other = await local.SeedProjectAsync();
                using var foreign = await client.GetAsync($"/api/projects/{other.Id}/behavioral-coverage/mappings/{id}", Token);
                Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            }

            using (var reopened = TestHost.Open(directory, retainDataDirectory: true, qualificationServices: Register))
            {
                var store = reopened.Services.GetRequiredService<IBehavioralMappingStore>();
                var current = await store.GetAsync(project, id, Token);
                Assert.True(current.MappingApproved);
                Assert.NotNull(current.Preview);
                driver.Available = false;
                Assert.Equal("NotCurrent", (await store.GetAsync(project, id, Token)).State);
                driver.Available = true;
                Assert.True((await store.GetAsync(project, id, Token)).MappingApproved);
                await Assert.ThrowsAsync<DomainException>(() => store.RevokeAsync(project, id, "wrong", Token));
                var revoked = await store.RevokeAsync(project, id, "REVOKE COVERAGE MAPPING " + id, Token);
                Assert.Equal("Revoked", revoked.State);
                Assert.False(revoked.MappingApproved);
                Assert.Equal("Revoked", (await store.RevokeAsync(project, id, "REVOKE COVERAGE MAPPING " + id, Token)).State);
                Assert.Equal("Revoked", (await store.GetAsync(project, id, Token)).State);
                var preview = current.Preview!;
                var review = new BehavioralReviewRequest(preview.RunId, preview.SourceSha256, preview.LineageSha256,
                    current.Criteria.Select(c => new BehavioralMapping(c.CriterionId, c.Cases)).ToArray());
                var obligations = preview.Criteria.Select(c => new BehavioralCriterionObligations(c.CriterionId,
                    c.Cases.Select(m => new BehavioralCaseObligations(m.CaseName, m.ProposedOperations)).ToArray())).ToArray();
                await Assert.ThrowsAsync<DomainException>(() => store.ApproveAsync(project,
                    new(new(review, obligations), "APPROVE COVERAGE MAPPING " + id), Token));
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
    public async Task Delayed_mapping_approval_cannot_override_concurrent_revocation()
    {
        var driver = new MappingDriverFixture();
        using var local = new TestHost
        {
            QualificationServices = services => services.AddSingleton<IBehavioralDriverEvidenceSource>(driver),
        };
        var fixture = new VerificationScopeTests(local);
        var (project, _, _, request) = await fixture.CoverageFixtureAsync();
        var store = local.Services.GetRequiredService<IBehavioralMappingStore>();
        var proposal = await store.PrepareAsync(project, request, Token);
        var approval = new BehavioralMappingApprovalRequest(request, proposal.Confirmation);
        var saved = await store.ApproveAsync(project, approval, Token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BeforeReturn = async cancellation =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(cancellation);
        };
        var pending = store.ApproveAsync(project, approval, Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.Equal("Revoked", (await store.RevokeAsync(project, saved.Id, "REVOKE COVERAGE MAPPING " + saved.Id, Token)).State);
        }
        finally
        {
            release.TrySetResult();
        }

        await Assert.ThrowsAsync<DomainException>(() => pending);
        Assert.Equal("Revoked", (await store.GetAsync(project, saved.Id, Token)).State);
    }

    [Fact]
    public async Task Mapping_approval_refuses_mutation_missing_obligations_stale_source_and_tampered_receipts()
    {
        var driver = new MappingDriverFixture();
        using var local = new TestHost
        {
            QualificationServices = services => services.AddSingleton<IBehavioralDriverEvidenceSource>(driver),
        };
        var fixture = new VerificationScopeTests(local);
        var (project, run, _, request) = await fixture.CoverageFixtureAsync();
        var store = local.Services.GetRequiredService<IBehavioralMappingStore>();
        var proposal = await store.PrepareAsync(project, request, Token);
        var changed = request.Obligations!.ToArray();
        var original = changed[4].Cases![0];
        var wrong = original.Operations!.ToArray();
        wrong[11] = Op("RequireHistoryItemCountEquals", "3");
        changed[4] = changed[4] with { Cases = [original with { Operations = wrong }] };
        await Assert.ThrowsAsync<DomainException>(() => store.PrepareAsync(project, request with { Obligations = changed }, Token));
        changed[4] = changed[4] with { Cases = [original with { Operations = null }] };
        await Assert.ThrowsAsync<DomainException>(() => store.PrepareAsync(project, request with { Obligations = changed }, Token));
        await Assert.ThrowsAsync<DomainException>(() => store.PrepareAsync(project,
            request with { Obligations = changed.Take(6).ToArray() }, Token));
        var saved = await store.ApproveAsync(project, new(request, proposal.Confirmation), Token);
        await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var proofs = await db.EngineeringSourceProvenance.Where(p => p.RunId == run).ToListAsync(Token);
        Assert.NotEmpty(proofs);
        db.EngineeringSourceProvenance.RemoveRange(proofs);
        await db.SaveChangesAsync(Token);
        Assert.Equal("NotCurrent", (await store.GetAsync(project, saved.Id, Token)).State);
        var receipt = await db.ActivityEvents.FirstAsync(e => e.ReferenceId == saved.Id &&
            e.Kind == "BehavioralMappingCriterionBound", Token);
        db.ActivityEvents.Remove(receipt);
        await db.SaveChangesAsync(Token);
        await Assert.ThrowsAsync<DomainException>(() => store.GetAsync(project, saved.Id, Token));
    }

    [Fact]
    public async Task Unsupported_CSV_mapping_cannot_be_approved_by_static_evidence()
    {
        using var local = new TestHost
        {
            QualificationServices = services => services.AddSingleton<IBehavioralDriverEvidenceSource>(new MappingDriverFixture()),
        };
        var fixture = new VerificationScopeTests(local);
        var (project, run, _) = await fixture.SeedAsync(outline: UncoveredCalculatorOutline);
        var source = await fixture.ReadSourceAsync(project, run);
        var review = new BehavioralReviewRequest(run, source.State.SourceFingerprint(), source.LineageSha256,
            [new("export:1", EvaluationCases)]);
        var request = new BehavioralCoveragePreviewRequest(review,
            [new("export:1", EvaluationCases.Select(name => new BehavioralCaseObligations(name, null)).ToArray())]);
        var store = local.Services.GetRequiredService<IBehavioralMappingStore>();
        await Assert.ThrowsAsync<DomainException>(() => store.PrepareAsync(project, request, Token));
        await Assert.ThrowsAsync<DomainException>(() => store.ApproveAsync(project, new(request, "APPROVE COVERAGE MAPPING " + new string('a', 64)), Token));
    }

    [Fact]
    public async Task Actual_owner_mapping_binds_real_historical_driver_without_inference_or_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_MAPPING_QUALIFICATION") != "1")
        {
            Assert.Skip("Explicit owner-local mapping and historical driver qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        var root = Required("CA_V8_REPO");
        string Hash(string file) => Sha256Hex.Of(File.ReadAllBytes(file)).Value;
        var pins = new NativeEvaluationBinderPins(root, Required("CA_V8_NODE"), Required("CA_V8_NODE_SHA256"),
            Required("CA_V8_DOCKER"), Required("CA_V8_DOCKER_SHA256"),
            EvaluationBinderPins.PilotFiles.ToDictionary(name => name, name => Hash(Path.Combine(root, name)), StringComparer.Ordinal),
            Required("CA_V8_RECEIPT_NAME"), Required("CA_V8_RECEIPT_SHA256"));
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        try
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
                JsonSerializer.Serialize(pins, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            using var local = new TestHost();
            var fixture = new VerificationScopeTests(local);
            var (project, _, _, request) = await fixture.CoverageFixtureAsync();
            var store = local.Services.GetRequiredService<IBehavioralMappingStore>();
            var proposal = await store.PrepareAsync(project, request, Token);
            var approved = await store.ApproveAsync(project, new(request, proposal.Confirmation), Token);
            var readback = await store.GetAsync(project, approved.Id, Token);
            Assert.True(readback.MappingApproved);
            Assert.False(readback.CoverageAuthorized);
            Assert.False(readback.ExecutionEnabled);
            Assert.False(readback.RuntimeQualified);
            Assert.False(readback.ProductAccepted);
            Assert.Equal(7, readback.Criteria.Count);
            Assert.Equal(proposal.Binding.Driver.EvidenceSha256, readback.Binding.Driver.EvidenceSha256);
            var revoked = await store.RevokeAsync(project, approved.Id, "REVOKE COVERAGE MAPPING " + approved.Id, Token);
            Assert.Equal("Revoked", revoked.State);
            await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            Assert.Empty(await db.NativePilotAdmissions.ToListAsync(Token));
            Assert.Empty(await db.NativeDispatchObligations.ToListAsync(Token));
            await File.WriteAllTextAsync(Required("CA_V8_REPORT"), JsonSerializer.Serialize(new
            {
                passed = true,
                commit = Required("CA_V8_COMMIT"),
                approvalId = approved.Id,
                driver = approved.Binding.Driver,
                criterionCount = approved.Criteria.Count,
                mappingApproved = readback.MappingApproved,
                revoked = revoked.State == "Revoked",
                coverageAuthorized = false,
                executionEnabled = false,
                runtimeQualified = false,
                productAccepted = false,
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), Token);
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
        }
    }
}
