using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D6ValidatedCommit = "10045312005a30b3f372dba8bf181a1920673dd1";
    private const string D7Version = "v8-contract-aware-d7-source-only-v1";

    private sealed record D7CommissionBinding(string Version, string Commit, ContractAwarePreparationBinding Preparation,
        string PreparationReportSha256, string PreparationValidationSha256)
    {
        public string Digest() => CanonicalJson.Hash(this).Value;

        public string Confirmation() => "AUTHORIZE V8 D7 SOURCE-ONLY COHORT " + Digest();
    }

    private sealed record D7ScenarioSlot(string BindingSha256, string Scenario, string RequestId,
        string ProjectId, string PlanSha256, string Model, int Generation);

    private sealed record D7HostSlot(string BindingSha256, string AdmissionSha256, string ProjectId, string RunId);

    private sealed record D7JobSlot(string BindingSha256, string AdmissionSha256, string ProjectId, string RunId, string JobId);

    private sealed record D7Completion(string BindingSha256, string Scenario, string ProjectId, string RunId,
        string SourceSha256, string LineageSha256, string ReviewSha256, string DiagnosticSha256,
        string DiagnosticReceiptSha256, string SourcePackageSha256, string CandidatePackageSha256,
        string MappingProposalSha256);

    // This gate is installed only by the explicitly opted-in owner-local commissioning host.
    // A reopened instance can read evidence but cannot resume a consumed commission, even if
    // the original process died before any project, job, host slot or inference was created.
    private sealed class D7CommissionLedger(string directory, D7CommissionBinding binding, D9SuccessorBinding? successor = null) : IContractAwareAdmissionGate
    {
        private readonly BoundedCommissionLedger writer = new(directory);
        private readonly Dictionary<string, ActualCandidateReviewPackage> completed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, D7Completion> completionBindings = new(StringComparer.Ordinal);
        private string? claimFileSha256;
        private bool claimedHere;
        private IServiceProvider? services;

        internal string DirectoryPath => writer.DirectoryPath;

        internal bool Consumed => writer.Consumed;

        internal string AuthorityDigest => successor?.Digest() ?? binding.Digest();

        private string AuthorityConfirmation => successor?.Confirmation() ?? binding.Confirmation();

        internal void AttachServices(IServiceProvider provider)
        {
            if (services is not null)
            {
                throw new InvalidOperationException("D7 host already attached.");
            }

            services = provider;
        }

        internal void Claim(JsonElement supplied, string digest, string confirmation)
        {
            if (successor is not null)
            {
                throw new InvalidOperationException("D9 requires environmental preflight and exact successor authorization.");
            }

            ClaimCore(supplied, digest, confirmation);
        }

        internal async Task ClaimSuccessorAsync(JsonElement supplied, string digest, string confirmation,
            Func<Task> preflight, CancellationToken cancellation)
        {
            var reviewed = successor ?? throw new InvalidOperationException("D9 successor binding required.");
            RequireD9Binding(reviewed, binding);
            if (Consumed)
            {
                throw new IOException("D9 successor already consumed; no replay.");
            }

            RequireAuthority(supplied, digest, confirmation);
            cancellation.ThrowIfCancellationRequested();
            await preflight();
            cancellation.ThrowIfCancellationRequested();
            ClaimCore(supplied, digest, confirmation);
        }

        private void RequireAuthority(JsonElement supplied, string digest, string confirmation)
        {
            if (digest != AuthorityDigest || CanonicalJson.Hash(supplied).Value != digest ||
                confirmation != AuthorityConfirmation)
            {
                throw new InvalidOperationException("Exact independently reconstructed commissioning confirmation required.");
            }
        }

        private void ClaimCore(JsonElement supplied, string digest, string confirmation)
        {
            if (binding.Version != D7Version || binding.Preparation.Version != ContractAwareVersion ||
                binding.Preparation.Commit != D6ValidatedCommit || binding.Preparation.DraftId != ContractAwareDraftId ||
                binding.Preparation.DraftId != BoundedSourceDiagnostic.ContractAwareDraftSha256 ||
                binding.Preparation.ConsumedBindingSha256 != FailedBoundedBinding ||
                binding.Preparation.MaximumInitialGenerationsPerScenario != 1 ||
                binding.Preparation.MaximumActualGenerations != 2 ||
                binding.Preparation.MaximumModelAttemptsPerTask != 3 ||
                binding.Preparation.MaximumRepairAdmissions != 0 ||
                !Sha256Hex.IsValid(binding.PreparationReportSha256) || !Sha256Hex.IsValid(binding.PreparationValidationSha256))
            {
                throw new InvalidOperationException("Exact independently reconstructed D7 confirmation required.");
            }

            RequireAuthority(supplied, digest, confirmation);
            PrivateDataDirectory.Ensure(DirectoryPath);
            if (Consumed)
            {
                throw new IOException("D7 authority already consumed; no replay.");
            }

            if (successor is null)
            {
                writer.WriteOnce("commission.claim", new { Binding = binding, Confirmation = confirmation });
            }
            else
            {
                writer.WriteOnce("commission.claim", new { Binding = successor, Confirmation = confirmation });
            }
            claimFileSha256 = BoundedHash(Path.Combine(DirectoryPath, "commission.claim"));
            claimedHere = true;
            RequireClaim();
        }

        internal void WriteOnce<T>(string name, T evidence)
        {
            RequireClaim();
            writer.WriteOnce(name, evidence);
        }

        private JsonElement Read(string name)
        {
            var path = Path.Combine(DirectoryPath, name);
            PrivateDataDirectory.ValidateFile(path);
            if (new FileInfo(path).Length is < 1 or > 16777216)
            {
                throw new InvalidOperationException("Missing, torn or oversized D7 evidence.");
            }

            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var value = document.RootElement.Clone();
            _ = CanonicalJson.Canonicalize(value);
            return value;
        }

        private void RequireClaim()
        {
            if (!claimedHere)
            {
                throw new InvalidOperationException("Only the original D7 claim session can admit generation.");
            }

            var claim = Read("commission.claim");
            if (BoundedHash(Path.Combine(DirectoryPath, "commission.claim")) != claimFileSha256 ||
                CanonicalJson.Hash(claim.GetProperty("binding")).Value != AuthorityDigest ||
                Field(claim, "confirmation") != AuthorityConfirmation)
            {
                throw new InvalidOperationException("D7 durable claim changed.");
            }
        }

        private ContractAwareScenario Scenario(string scenario) =>
            binding.Preparation.Scenarios.SingleOrDefault(item => item.Scenario == scenario)
                ?? throw new InvalidOperationException("Unknown D7 scenario.");

        private D7ScenarioSlot RequirePlan(string scenario, string requestId, ImplementationPlan plan)
        {
            var review = Scenario(scenario);
            var model = Field(binding.Preparation.ModelPins, "coder");
            var expected = BuildCandidatePlanning(plan.ProjectId, model, review.Specification, review.Outline,
                DateTimeOffset.UnixEpoch).Plan;
            if (requestId != review.RequestId || plan.Status != ImplementationPlanStatus.Approved ||
                plan.Model != model || plan.Revision != expected.Revision ||
                plan.SpecificationVersion != expected.SpecificationVersion ||
                plan.SpecificationSha256 != expected.SpecificationSha256 ||
                plan.ArchitectureSha256 != expected.ArchitectureSha256 ||
                CanonicalJson.Hash(plan.Outline).Value != review.OutlineSha256 || plan.PlanSha256 != expected.PlanSha256 ||
                plan.ProjectId.Value == review.TemplateProjectId)
            {
                throw new InvalidOperationException("D7 live approved plan does not match independent review.");
            }

            return new D7ScenarioSlot(AuthorityDigest, scenario, requestId, plan.ProjectId.Value, plan.PlanSha256, model, 1);
        }

        private static BoundedGenerationAdmission Grant(D7ScenarioSlot slot) => new(slot.BindingSha256,
            ContractAwareDraftId, slot.Scenario, slot.RequestId, slot.ProjectId, slot.PlanSha256, slot.Model);

        internal BoundedGenerationAdmission Reserve(string scenario, string requestId, ImplementationPlan plan)
        {
            RequireClaim();
            var slot = RequirePlan(scenario, requestId, plan);
            if (scenario == "negative-history-persistence")
            {
                // A preceding reservation or successful job is not enough. Only the live
                // session's fully recaptured positive package can make the negative eligible.
                RequireCompletionFiles("positive");
                if (completed["positive"].ProjectId == slot.ProjectId)
                {
                    throw new InvalidOperationException("Distinct D7 projects required.");
                }
            }

            writer.WriteOnce(scenario + ".admission", slot);
            return Grant(slot);
        }

        public async Task RequireAndConsumeAsync(AppDbContext context, EngineeringRunState state, BoundedGenerationAdmission grant,
            CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            RequireClaim();
            var slot = RequirePlan(grant.Scenario, grant.RequestId, state.Planning.RequireCurrentApprovedPlan());
            if (context.Database.CurrentTransaction is null || Grant(slot) != grant ||
                state.Planning.Specification!.Content != Scenario(grant.Scenario).Specification ||
                state.Run.PlanSha256 != slot.PlanSha256 || state.Run.Model != slot.Model ||
                CanonicalJson.Hash(Read(grant.Scenario + ".admission")) != CanonicalJson.Hash(slot))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            if (grant.Scenario == "negative-history-persistence")
            {
                RequireCompletionFiles("positive");
                await RequireCandidateAsync(context, completed["positive"], cancellation);
                RequireCompletionFiles("positive");
                if (completed["positive"].ProjectId == grant.ProjectId)
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }
            }

            cancellation.ThrowIfCancellationRequested();
            RequireClaim();
            // The filesystem slot is consumed before the DB admission commits. Even a
            // rollback or interruption between these two operations does not refund it.
            writer.WriteOnce(grant.Scenario + ".host-admission", new D7HostSlot(AuthorityDigest,
                grant.Digest(), grant.ProjectId, state.Run.Id));
        }

        public async Task RequireAndConsumeJobAsync(AppDbContext context, EngineeringRunState state, BoundedGenerationAdmission grant,
            JobId jobId, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            RequireClaim();
            var slot = RequirePlan(grant.Scenario, grant.RequestId, state.Planning.RequireCurrentApprovedPlan());
            if (context.Database.CurrentTransaction is null || Grant(slot) != grant ||
                state.Planning.Specification!.Content != Scenario(grant.Scenario).Specification ||
                CanonicalJson.Hash(Read(grant.Scenario + ".admission")) != CanonicalJson.Hash(slot) ||
                CanonicalJson.Hash(Read(grant.Scenario + ".host-admission")) != CanonicalJson.Hash(
                    new D7HostSlot(AuthorityDigest, grant.Digest(), grant.ProjectId, state.Run.Id)))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            if (grant.Scenario == "negative-history-persistence")
            {
                RequireCompletionFiles("positive");
                await RequireCandidateAsync(context, completed["positive"], cancellation);
                RequireCompletionFiles("positive");
            }

            cancellation.ThrowIfCancellationRequested();
            RequireClaim();
            writer.WriteOnce(grant.Scenario + ".dispatch", new D7JobSlot(AuthorityDigest, grant.Digest(),
                grant.ProjectId, state.Run.Id, jobId.Value));
        }

        internal async Task CompleteAsync(ActualCandidateReviewPackage candidate, CancellationToken cancellation)
        {
            RequireClaim();
            if (completed.ContainsKey(candidate.Scenario))
            {
                throw new IOException("D7 completion already recorded.");
            }

            var provider = services ?? throw new InvalidOperationException("D7 host not attached.");
            await using var db = await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellation);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
            await RequireCandidateAsync(db, candidate, cancellation);
            var completion = Completion(candidate);
            writer.WriteOnce(candidate.Scenario + ".complete.json", completion);
            await transaction.CommitAsync(cancellation);
            completed.Add(candidate.Scenario, candidate);
            completionBindings.Add(candidate.Scenario, completion);
            RequireCompletionFiles(candidate.Scenario);
        }

        private D7Completion Completion(ActualCandidateReviewPackage candidate)
        {
            var scenario = candidate.Scenario;
            return new D7Completion(AuthorityDigest, scenario, candidate.ProjectId, candidate.RunId,
                candidate.Scope.SourceFingerprint!, candidate.Scope.LineageSha256!,
                BoundedHash(Path.Combine(DirectoryPath, scenario + ".review.json")),
                BoundedHash(Path.Combine(DirectoryPath, scenario + ".diagnostic.json")),
                BoundedHash(Path.Combine(DirectoryPath, scenario + ".diagnostic-receipt.json")),
                BoundedHash(Path.Combine(DirectoryPath, scenario + ".source.json")),
                candidate.PackageSha256, candidate.Mapping.ApprovalSha256);
        }

        private void RequireCompletionFiles(string scenario)
        {
            if (!completed.TryGetValue(scenario, out var candidate) ||
                !completionBindings.TryGetValue(scenario, out var original) || Completion(candidate) != original ||
                CanonicalJson.Hash(Read(scenario + ".complete.json")) != CanonicalJson.Hash(original) ||
                CanonicalJson.Hash(Read(scenario + ".review.json")) != CanonicalJson.Hash(candidate))
            {
                throw new InvalidOperationException("Exact completed D7 candidate evidence required.");
            }
        }

        private async Task RequireCandidateAsync(AppDbContext db, ActualCandidateReviewPackage candidate, CancellationToken cancellation)
        {
            var scenario = candidate.Scenario;
            var review = Scenario(scenario);
            var project = ProjectId.Parse(candidate.ProjectId);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, candidate.RunId, cancellation);
            var slot = RequirePlan(scenario, review.RequestId, source.State.Planning.RequireCurrentApprovedPlan());
            var grant = Grant(slot);
            Assert.Equal(CanonicalJson.Hash(slot), CanonicalJson.Hash(Read(scenario + ".admission")));
            Assert.Equal(CanonicalJson.Hash(new D7HostSlot(AuthorityDigest, grant.Digest(), project.Value, candidate.RunId)),
                CanonicalJson.Hash(Read(scenario + ".host-admission")));
            Assert.Equal(binding.Commit, candidate.Commit);
            Assert.Equal(review.ExpectedOutcome, candidate.ExpectedOutcome);
            Assert.Equal(review.Specification, candidate.Specification);
            Assert.Equal(review.Specification, source.State.Planning.Specification!.Content);
            Assert.Equal(review.OutlineSha256, CanonicalJson.Hash(candidate.Outline).Value);
            Assert.Equal(slot.Model, candidate.Model);
            Assert.Equal(Field(binding.Preparation.ModelPins, "coderDigest"), candidate.ModelDigest);
            Assert.Equal(Field(binding.Preparation.ModelPins, "qa"), candidate.QaModel);
            Assert.Equal(Field(binding.Preparation.ModelPins, "qaDigest"), candidate.QaModelDigest);
            Assert.Equal(Field(binding.Preparation.ModelPins, "serverVersion"), candidate.ServerVersion);
            Assert.False(candidate.ExecutionEnabled);
            Assert.False(candidate.MappingApproved);
            Assert.Equal(EngineeringRunStatus.Generated, source.State.Run.Status);
            Assert.True(source.LatestSource);
            Assert.True(source.SourceDiagnosticCurrent);
            Assert.Equal(candidate.Scope.SourceFingerprint, source.State.SourceFingerprint());
            Assert.Equal(candidate.Scope.LineageSha256, source.LineageSha256);
            var scope = StaticWebVerificationScope.Preview(source);
            Assert.Equal("SCOPE_CANDIDATE", scope.Status);
            Assert.Empty(scope.Blockers);
            Assert.False(scope.ExecutionEnabled);
            Assert.Equal(CanonicalJson.Hash(candidate.Scope), CanonicalJson.Hash(scope));
            var archive = StaticWebSourceArchive.Build(source, scope.ReviewBindingSha256!);
            Assert.Equal(archive.ArchiveSha256, candidate.ArchiveSha256);
            Assert.Equal(archive.BindingSha256, candidate.ArchiveBindingSha256);
            Assert.Equal(CanonicalJson.Hash(candidate.SourceFiles), CanonicalJson.Hash(source.State.Sources.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray()));
            var sourcePackage = Read(scenario + ".source.json");
            Assert.Equal(CanonicalJson.Hash(scope), CanonicalJson.Hash(sourcePackage.GetProperty("scope")));
            Assert.Equal(CanonicalJson.Hash(candidate.SourceFiles), CanonicalJson.Hash(sourcePackage.GetProperty("sourceFiles")));
            Assert.Equal(CanonicalJson.Hash(candidate), CanonicalJson.Hash(Read(scenario + ".review.json")));

            var result = Read(scenario + ".diagnostic.json");
            var packageHash = BoundedHash(Path.Combine(DirectoryPath, scenario + ".source.json"));
            RequireCleanBoundedDiagnostic(result, 0, scope.SourceFingerprint!, packageHash);
            var receipt = Read(scenario + ".diagnostic-receipt.json").Deserialize<BoundedSourceDiagnosticReceipt>(CandidatePreparationJson)!;
            Assert.True(receipt.Matches(project, source));
            Assert.Equal(AuthorityDigest, receipt.CommissionBindingSha256);
            Assert.Equal(binding.Preparation.DiagnosticSha256, receipt.DiagnosticSha256);
            Assert.Equal(packageHash, receipt.PackageSha256);
            Assert.Equal(CanonicalJson.Hash(result).Value, receipt.ResultSha256);
            var diagnosticEvent = await db.ActivityEvents.AsNoTracking().SingleAsync(row => row.ProjectId == project &&
                row.Kind == "BoundedSourceDiagnosticRecorded", cancellation);
            using (var recorded = JsonDocument.Parse(diagnosticEvent.PayloadJson!))
            {
                Assert.Equal(receipt.Digest(), CanonicalJson.Hash(recorded.RootElement).Value);
            }

            var projectRow = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == project, cancellation);
            Assert.Equal(slot.RequestId, projectRow.RequestId);
            var jobId = source.State.Run.JobId ?? throw new InvalidOperationException("D7 job not attached.");
            var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.Id == jobId, cancellation);
            Assert.Equal<JobState>(JobState.Succeeded, job.State);
            Assert.Equal<ProjectId?>(project, job.ProjectId);
            Assert.Equal(1, job.Attempt);
            Assert.Equal(EngineeringService.JobKind, job.Kind);
            var jobPayload = JsonSerializer.Deserialize<EngineeringRunJob>(job.PayloadJson, CandidatePreparationJson)!;
            Assert.Equal(grant.Digest(), jobPayload.BoundedAdmissionSha256);
            Assert.Equal(candidate.RunId, jobPayload.RunId);
            Assert.Equal(project.Value, jobPayload.ProjectId);
            var run = Read(scenario + ".run");
            Assert.Equal(project.Value, Field(run, "projectId"));
            Assert.Equal(candidate.RunId, Field(run, "runId"));
            Assert.Equal(jobId.Value, Field(run, "jobId"));
            Assert.Equal(CanonicalJson.Hash(new D7JobSlot(AuthorityDigest, grant.Digest(), project.Value, candidate.RunId, jobId.Value)),
                CanonicalJson.Hash(Read(scenario + ".dispatch")));
            Assert.Equal("Succeeded", Field(Read(scenario + ".job-result"), "state"));
            Assert.Equal(1, await db.EngineeringRuns.CountAsync(row => row.ProjectId == project, cancellation));
            Assert.False(await db.EngineeringSourceInheritance.AnyAsync(row => row.RunId == candidate.RunId, cancellation));
            Assert.False(await db.ActivityEvents.AnyAsync(row => row.ProjectId == project &&
                row.Kind == "BehavioralMappingApproved", cancellation));

            var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(row => row.RunId == candidate.RunId)
                .OrderBy(row => row.Sequence).ToArrayAsync(cancellation);
            Assert.Equal(review.Outline.Tasks.Count, writes.Length);
            Assert.Equal(writes.Length, candidate.Provenance.Count);
            Assert.Equal(writes.Length, candidate.Provenance.Select(item => item.LeaseId).Distinct().Count());
            var before = SourceFingerprints.OfAny([]);
            for (var index = 0; index < writes.Length; index++)
            {
                var write = writes[index];
                var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(row =>
                    row.RunId == candidate.RunId && row.LeaseId == write.LeaseId, cancellation);
                var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(row =>
                    row.ProjectId == project && row.Id == write.LeaseId, cancellation);
                Assert.Equal(review.Outline.Tasks[index].Id, proof.WorkItemId);
                Assert.Equal(slot.PlanSha256, proof.PlanSha256);
                Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
                Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                Assert.Equal(slot.Model, lease.Model);
                Assert.Equal(candidate.ModelDigest, lease.ModelDigest);
                Assert.Equal(EngineeringRunState.ReferenceFor(candidate.RunId, proof.WorkItemId), lease.ReferenceId);
                Assert.Equal(before, write.BeforeSourceSha256);
                Assert.Equal(before, proof.BeforeSourceSha256);
                Assert.Equal(before, lease.SourceSha256);
                Assert.Equal(write.AfterSourceSha256, proof.AfterSourceSha256);
                Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
                Assert.True(Sha256Hex.IsValid(proof.ChangesSha256));
                Assert.Equal(new ActualCandidateSourceReceipt(write.Sequence, proof.WorkItemId, lease.Id, lease.Model,
                    lease.ModelDigest!, lease.ResponseSha256!, before, write.AfterSourceSha256, proof.ChangesSha256),
                    candidate.Provenance[index]);
                before = write.AfterSourceSha256;
            }

            Assert.Equal(scope.SourceFingerprint, before);
            var provider = services ?? throw new InvalidOperationException("D7 host not attached.");
            var mappings = EvaluationCases.Select((name, index) =>
                new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
            var request = new BehavioralCoveragePreviewRequest(
                new BehavioralReviewRequest(candidate.RunId, scope.SourceFingerprint!, scope.LineageSha256, mappings),
                mappings.Select((item, index) => new BehavioralCriterionObligations(item.CriterionId,
                    [new(item.Cases[0], ExpectedAssertionOperations[index])])).ToArray());
            Assert.Equal(CanonicalJson.Hash(request), CanonicalJson.Hash(candidate.MappingRequest));
            var mapping = BehavioralCoveragePreviewService.Capture(project, source, request,
                provider.GetRequiredService<IBehavioralContractInspector>(), provider.GetRequiredService<IBehavioralAssertionProjector>());
            Assert.True(mapping.StaticSequencesMatch);
            Assert.False(mapping.CoverageAuthorized);
            Assert.Equal(7, mapping.Criteria.Count);
            Assert.Equal(CanonicalJson.Hash(mapping), CanonicalJson.Hash(candidate.Mapping.Preview));
            Assert.Equal(scope.SourceFingerprint, candidate.Mapping.Binding.SourceSha256);
            Assert.Equal(scope.LineageSha256, candidate.Mapping.Binding.LineageSha256);
            Assert.Equal(slot.PlanSha256, candidate.Mapping.Binding.PlanSha256);
            Assert.Equal(candidate.ProjectId, candidate.Mapping.Binding.ProjectId);
            Assert.Equal(candidate.RunId, candidate.Mapping.Binding.RunId);
            Assert.Equal(scope.SpecificationSha256, candidate.Mapping.Binding.SpecificationSha256);
            Assert.Equal(scope.ArchitectureSha256, candidate.Mapping.Binding.ArchitectureSha256);
            Assert.Equal(mapping.PreviewSha256, candidate.Mapping.Binding.PreviewSha256);
            Assert.Equal(mapping.Projection.ProjectionSha256, candidate.Mapping.Binding.ProjectionSha256);
            Assert.Equal(mapping.ContractSha256, candidate.Mapping.Binding.ContractSha256);
            Assert.Equal(7, candidate.Mapping.Binding.CriterionCount);
            Assert.Equal(CanonicalJson.Hash(candidate.Mapping.Criteria).Value, candidate.Mapping.Binding.CriteriaSha256);
            Assert.False(candidate.Mapping.CoverageAuthorized);
        }
    }
}
