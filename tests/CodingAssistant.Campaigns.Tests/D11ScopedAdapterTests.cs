using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Review;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D11PreparedCommit = "efb8445b331f9c93b58f21aeaa52b98dc466bf6d";

    private sealed record D11ScopedBinding(string Commit, D11Preparation Preparation,
        string PreparationReportSha256, string PreparationValidationSha256)
    {
        public string Digest() => CanonicalJson.Hash(this).Value;

        public string Confirmation() => "AUTHORIZE V8 D11 SCOPED SOURCE ONLY " + Digest();
    }

    private sealed record D11RepairSlot(string AuthoritySha256, string GrantSha256, int Number,
        string ProjectId, string JobId, string BindingSha256, string ParentRunId, string ChildRunId);

    private sealed record D11PositiveCompletion(string ProjectId, string RunId, string ReceiptSha256,
        string PackageSha256, string DiagnosticFileSha256);

    // No owner-facing Commission entrypoint in this slice. The disposable test host is the only
    // registration; the production host and historical ledgers cannot supply these capabilities.
    private sealed class D11ScopedLedger(string directory, D11ScopedBinding binding, bool requireReviewPackage = false,
        D11LiveBinding? live = null) : ICorrectiveQualificationAdmissionGate
    {
        private readonly BoundedCommissionLedger writer = new(directory);
        private string? claimHash;
        private D11PositiveCompletion? completion;
        private string? positiveReviewHash;
        private readonly Dictionary<string, string> diagnosticHashes = new(StringComparer.Ordinal);

        private string Digest => live?.Digest() ?? binding.Digest();
        private string Confirmation => live?.Confirmation() ?? binding.Confirmation();

        internal void Claim(JsonElement supplied, string digest, string confirmation)
        {
            var preparation = binding.Preparation;
            if (preparation.Version != D11Version || preparation.DraftId != D11Draft ||
                preparation.Commit != D11PreparedCommit || preparation.D10Commit != D10Accepted ||
                preparation.ConsumedD9Binding != D9Consumed || preparation.MaximumInitialGenerationsPerScenario != 1 ||
                preparation.MaximumModelAttemptsPerTask != 3 || preparation.MaximumPositiveCorrectiveAdmissions != 2 ||
                preparation.MaximumNegativeCorrectiveAdmissions != 0 ||
                !preparation.ProposedPaths.SequenceEqual(EfCorrectiveQualificationEvidence.AllowedPaths, StringComparer.Ordinal) ||
                !Sha256Hex.IsValid(binding.PreparationReportSha256) || !Sha256Hex.IsValid(binding.PreparationValidationSha256) ||
                !HexCommit(binding.Commit) || digest != Digest || CanonicalJson.Hash(supplied).Value != Digest ||
                confirmation != Confirmation || (live is not null && live.Scoped.Digest() != binding.Digest()) ||
                CanonicalJson.Hash(preparation.Scenarios) != CanonicalJson.Hash(BoundedScenarios.Select(scenario =>
                    ReviewD11Scenario(scenario, Field(preparation.ModelPins, "coder"))).ToArray()))
            {
                throw new InvalidOperationException("D11 exact scoped binding required.");
            }

            PrivateDataDirectory.Ensure(directory);
            if (writer.Consumed)
            {
                throw new IOException("D11 authority already consumed.");
            }

            writer.WriteOnce("commission.claim", new { Binding = live is null ? (object)binding : live, Confirmation = confirmation });
            claimHash = BoundedHash(Path.Combine(directory, "commission.claim"));
            RequireClaim();
        }

        private static bool HexCommit(string value) => value.Length == 40 &&
            value.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');

        private JsonElement Read(string name)
        {
            var path = Path.Combine(directory, name);
            PrivateDataDirectory.ValidateFile(path);
            if (new FileInfo(path).Length is < 1 or > 16777216)
            {
                throw new InvalidOperationException("Missing, torn or oversized D11 slot.");
            }

            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            _ = CanonicalJson.Canonicalize(document.RootElement);
            return document.RootElement.Clone();
        }

        private void RequireClaim()
        {
            if (claimHash is null || BoundedHash(Path.Combine(directory, "commission.claim")) != claimHash)
            {
                throw new InvalidOperationException("D11 claim is not current in this session.");
            }

            var claim = Read("commission.claim");
            if (CanonicalJson.Hash(claim.GetProperty("binding")).Value != Digest || Field(claim, "confirmation") != Confirmation)
            {
                throw new InvalidOperationException("D11 claim changed.");
            }
        }

        internal Task RequireActiveCallAsync(AgentCall call, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            RequireClaim();
            var positivePath = Path.Combine(directory, "positive.admission");
            if (completion is null && File.Exists(positivePath))
            {
                var grant = Read("positive.admission").Deserialize<BoundedGenerationAdmission>(CandidatePreparationJson);
                if (grant is not null && grant.ProjectId == call.ProjectId.Value && grant.CommissionBindingSha256 == Digest &&
                    File.Exists(Path.Combine(directory, "positive.dispatch")))
                {
                    return Task.CompletedTask;
                }
            }

            if (completion is not null && File.Exists(Path.Combine(directory, "negative-history-persistence.admission")) &&
                !File.Exists(Path.Combine(directory, "negative-history-persistence.complete.json")))
            {
                RequireCompletionFiles();
                RequirePositiveReview();
                var grant = Read("negative-history-persistence.admission").Deserialize<BoundedGenerationAdmission>(CandidatePreparationJson);
                if (grant is not null && grant.ProjectId == call.ProjectId.Value && grant.CommissionBindingSha256 == Digest &&
                    File.Exists(Path.Combine(directory, "negative-history-persistence.dispatch")) &&
                    call.Role == CodingAssistant.Domain.Agents.AgentRole.SoftwareEngineer)
                {
                    return Task.CompletedTask;
                }
            }

            throw new DomainException(ErrorCode.InvalidState);
        }

        internal async Task<string[]> RequireCorrectivePathsAsync(AppDbContext db, ProjectId project, string runId,
            CancellationToken cancellation)
        {
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, cancellation);
            var (grant, root) = await RequirePositiveRootAsync(db, source.State, cancellation);
            var scope = StaticWebVerificationScope.Preview(source);
            if (root != runId || source.SourceDiagnosticCurrent || !source.LatestSource || scope.Status != "SCOPE_CANDIDATE")
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var prefix = "positive." + HexId.Require(runId);
            var package = Read(prefix + ".source.json");
            var diagnostic = Read(prefix + ".diagnostic.json");
            if (!diagnosticHashes.TryGetValue(runId, out var observed) ||
                observed != BoundedHash(Path.Combine(directory, prefix + ".diagnostic.json")) ||
                grant.Scenario != "positive" || Field(diagnostic, "version") != BoundedSourceDiagnostic.Version ||
                Field(diagnostic, "disposition") != "SOURCE_CONTRACT_VIOLATIONS" ||
                Field(diagnostic, "sourceSha256") != scope.SourceFingerprint ||
                Field(diagnostic, "packageSha256") != BoundedHash(Path.Combine(directory, prefix + ".source.json")) ||
                CanonicalJson.Hash(package.GetProperty("scope")) != CanonicalJson.Hash(scope) ||
                CanonicalJson.Hash(package.GetProperty("sourceFiles")) !=
                CanonicalJson.Hash(source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var findings = diagnostic.GetProperty("findings").EnumerateArray().ToArray();
            if (findings.Length == 0 || findings.Any(item => Field(item, "severity") != "violation" ||
                !binding.Preparation.ProposedPaths.Contains(Field(item, "file"), StringComparer.Ordinal)))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            return findings.Select(item => Field(item, "file")).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        }

        private void RequirePositiveReview()
        {
            if (requireReviewPackage && (positiveReviewHash is null ||
                BoundedHash(Path.Combine(directory, "positive.review-package.json")) != positiveReviewHash))
            {
                throw new InvalidOperationException("D11 exact positive review package is required.");
            }
        }

        internal void RecordReviewPackage(D11CandidatePackage package)
        {
            RequireClaim();
            if (package.CommissionSha256 != Digest || package.ExecutionEnabled || package.MappingApproved ||
                package.Mapping.Binding.RunId != package.FinalRunId || package.Mapping.CoverageAuthorized)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var prefix = package.Scenario + "." + HexId.Require(package.FinalRunId);
            var receipt = Read(prefix + ".diagnostic-receipt.json").Deserialize<BoundedSourceDiagnosticReceipt>(CandidatePreparationJson)!;
            if (receipt.Digest() != package.DiagnosticReceiptSha256 || receipt.ProjectId != package.ProjectId ||
                receipt.SourceSha256 != package.Scope.SourceFingerprint || receipt.LineageSha256 != package.Scope.LineageSha256 ||
                BoundedHash(Path.Combine(directory, prefix + ".source.json")) != receipt.PackageSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (CanonicalJson.Hash(Read(prefix + ".diagnostic.json")).Value != receipt.ResultSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var name = package.Scenario + ".review-package.json";
            writer.WriteOnce(name, package);
            if (package.Scenario == "positive")
            {
                positiveReviewHash = BoundedHash(Path.Combine(directory, name));
            }
        }

        private ContractAwareScenario Scenario(string scenario) =>
            binding.Preparation.Scenarios.Single(item => item.Scenario == scenario);

        private BoundedGenerationAdmission Grant(string scenario, string requestId, ImplementationPlan plan)
        {
            var reviewed = Scenario(scenario);
            var model = Field(binding.Preparation.ModelPins, "coder");
            var expected = BuildCandidatePlanning(plan.ProjectId, model, reviewed.Specification, reviewed.Outline,
                DateTimeOffset.UnixEpoch).Plan;
            if (requestId != reviewed.RequestId || plan.ProjectId.Value == reviewed.TemplateProjectId ||
                plan.Status != ImplementationPlanStatus.Approved || plan.Model != model ||
                plan.Revision != expected.Revision || plan.SpecificationVersion != expected.SpecificationVersion ||
                plan.SpecificationSha256 != expected.SpecificationSha256 || plan.ArchitectureSha256 != expected.ArchitectureSha256 ||
                plan.PlanSha256 != expected.PlanSha256 || CanonicalJson.Hash(plan.Outline).Value != reviewed.OutlineSha256)
            {
                throw new InvalidOperationException("D11 live plan differs from review.");
            }

            return new(Digest, D11Draft, scenario, requestId, plan.ProjectId.Value, plan.PlanSha256, model);
        }

        internal BoundedGenerationAdmission Reserve(string scenario, string requestId, ImplementationPlan plan)
        {
            RequireClaim();
            var grant = Grant(scenario, requestId, plan);
            if (scenario != "positive")
            {
                RequireCompletionFiles();
                RequirePositiveReview();
                if (completion!.ProjectId == grant.ProjectId)
                {
                    throw new InvalidOperationException("Distinct D11 projects required.");
                }
            }

            writer.WriteOnce(scenario + ".admission", grant);
            return grant;
        }

        private void RequireSlot(EngineeringRunState state, BoundedGenerationAdmission grant)
        {
            RequireClaim();
            if (!BoundedSourceDiagnostic.CorrectiveProfile(state) ||
                Grant(grant.Scenario, grant.RequestId, state.Planning.RequireCurrentApprovedPlan()) != grant ||
                state.Planning.Specification!.Content != Scenario(grant.Scenario).Specification ||
                state.Run.PlanSha256 != grant.PlanSha256 || state.Run.Model != grant.Model ||
                CanonicalJson.Hash(Read(grant.Scenario + ".admission")) != CanonicalJson.Hash(grant))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }
        }

        public async Task RequireAndConsumeAsync(AppDbContext context, EngineeringRunState state, BoundedGenerationAdmission grant,
            CancellationToken cancellation)
        {
            RequireSlot(state, grant);
            if (context.Database.CurrentTransaction is null)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            if (grant.Scenario != "positive")
            {
                RequirePositiveReview();
                await RequirePositiveAsync(context, cancellation);
            }

            cancellation.ThrowIfCancellationRequested();
            writer.WriteOnce(grant.Scenario + ".host-admission", new D7HostSlot(Digest, grant.Digest(), grant.ProjectId, state.Run.Id));
        }

        public async Task RequireAndConsumeJobAsync(AppDbContext context, EngineeringRunState state, BoundedGenerationAdmission grant,
            JobId jobId, CancellationToken cancellation)
        {
            RequireSlot(state, grant);
            if (context.Database.CurrentTransaction is null ||
                CanonicalJson.Hash(Read(grant.Scenario + ".host-admission")) !=
                CanonicalJson.Hash(new D7HostSlot(Digest, grant.Digest(), grant.ProjectId, state.Run.Id)))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            if (grant.Scenario != "positive")
            {
                RequirePositiveReview();
                await RequirePositiveAsync(context, cancellation);
            }

            cancellation.ThrowIfCancellationRequested();
            writer.WriteOnce(grant.Scenario + ".dispatch", new D7JobSlot(Digest, grant.Digest(), grant.ProjectId, state.Run.Id, jobId.Value));
        }

        private async Task<(BoundedGenerationAdmission Grant, string Root)> RequireRootAsync(AppDbContext db,
            EngineeringRunState state, string scenario, CancellationToken cancellation)
        {
            var (grant, root) = await EfCorrectiveQualificationEvidence.RequireInitialAsync(db, state.Run.ProjectId, state, cancellation);
            RequireSlot(state, grant);
            if (grant.Scenario != scenario)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var original = await db.EngineeringRuns.AsNoTracking().SingleAsync(row => row.Id == root &&
                row.ProjectId == state.Run.ProjectId, cancellation);
            if (CanonicalJson.Hash(Read(scenario + ".host-admission")) !=
                CanonicalJson.Hash(new D7HostSlot(Digest, grant.Digest(), grant.ProjectId, root)) ||
                CanonicalJson.Hash(Read(scenario + ".dispatch")) !=
                CanonicalJson.Hash(new D7JobSlot(Digest, grant.Digest(), grant.ProjectId, root, original.JobId!.Value.Value)))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(write =>
                db.EngineeringRuns.Any(run => run.ProjectId == state.Run.ProjectId && run.Id == write.RunId))
                .ToArrayAsync(cancellation);
            foreach (var write in writes)
            {
                if (!await db.InferenceLeases.AnyAsync(lease => lease.ProjectId == state.Run.ProjectId &&
                    lease.Id == write.LeaseId && lease.Model == grant.Model &&
                    lease.ModelDigest == Field(binding.Preparation.ModelPins, "coderDigest"), cancellation))
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }
            }

            return (grant, root);
        }

        private Task<(BoundedGenerationAdmission Grant, string Root)> RequirePositiveRootAsync(AppDbContext db,
            EngineeringRunState state, CancellationToken cancellation, bool allowCompleted = false)
        {
            if (!allowCompleted && completion is not null)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            return RequireRootAsync(db, state, "positive", cancellation);
        }

        private D11RepairSlot RepairSlot(LineageRepairAuthorization authority, RepairCycleBinding repair, JobId job)
        {
            var origin = repair.DelegatedOrigin;
            if (origin?.Lineage is not { } lineage || lineage.Admission is < 1 or > 2 ||
                origin.GrantId != authority.Id || lineage.AuthoritySha256 != authority.ApprovalSha256 ||
                repair.Model != Field(binding.Preparation.ModelPins, "coder") ||
                repair.ModelDigest != Field(binding.Preparation.ModelPins, "coderDigest") ||
                repair.StagedProtocol is not null || repair.Successor is not null ||
                repair.AuthorizedPaths.Length == 0 || repair.AuthorizedPaths.Any(path =>
                    !binding.Preparation.ProposedPaths.Contains(path, StringComparer.Ordinal)))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            return new(Digest, authority.ApprovalSha256, lineage.Admission, repair.ProjectId, job.Value,
                repair.Digest(), repair.ParentRunId, repair.ChildRunId);
        }

        public async Task RequireAndConsumeRepairAsync(AppDbContext context, EngineeringRunState parent,
            LineageRepairAuthorization authority, RepairCycleBinding repair, JobId jobId, CancellationToken cancellation)
        {
            var (grant, root) = await RequirePositiveRootAsync(context, parent, cancellation);
            EfCorrectiveQualificationEvidence.RequireScope(authority, grant, root, parent.Run.PlanSha256);
            var slot = RepairSlot(authority, repair, jobId);
            var entries = authority.Admissions();
            if (context.Database.CurrentTransaction is null || slot.ProjectId != grant.ProjectId ||
                repair.ParentRunId != parent.Run.Id || repair.ParentSourceSha256 != parent.SourceFingerprint() ||
                repair.PlanSha256 != grant.PlanSha256 || slot.Number != entries.Count + 1 ||
                await context.Jobs.CountAsync(row => row.ProjectId == parent.Run.ProjectId &&
                    row.Kind == RepairCycleHandler.JobKind, cancellation) != entries.Count)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if (entries.Count != 0)
            {
                var prior = entries[^1];
                var previous = Read("positive.repair-" + prior.Number);
                if (Field(previous, "grantSha256") != authority.ApprovalSha256 ||
                    Field(previous, "bindingSha256") != prior.BindingSha256 ||
                    Field(previous, "childRunId") != parent.Run.Id || Field(previous, "jobId") != prior.JobId)
                {
                    throw new DomainException(ErrorCode.DelegationNotAuthorized);
                }
            }

            cancellation.ThrowIfCancellationRequested();
            writer.WriteOnce("positive.repair-" + slot.Number, slot);
        }

        public async Task RequireCurrentRepairAsync(AppDbContext context, EngineeringRunState child,
            RepairCycleBinding repair, JobId jobId, CancellationToken cancellation)
        {
            var (grant, root) = await RequirePositiveRootAsync(context, child, cancellation);
            var authority = await EfLineageRepairStore.FindAsync(context, child.Run.ProjectId,
                repair.DelegatedOrigin!.GrantId, cancellation);
            EfCorrectiveQualificationEvidence.RequireScope(authority, grant, root, child.Run.PlanSha256);
            authority.RequireConsumed(jobId.Value, repair);
            var slot = RepairSlot(authority, repair, jobId);
            if (context.Database.CurrentTransaction is null || slot.ProjectId != grant.ProjectId ||
                slot.ChildRunId != child.Run.Id || CanonicalJson.Hash(Read("positive.repair-" + slot.Number)) != CanonicalJson.Hash(slot))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }
        }

        private async Task RequireRepairFilesAsync(AppDbContext db, ProjectId project, CancellationToken cancellation)
        {
            var jobs = await db.Jobs.AsNoTracking().Where(row => row.ProjectId == project &&
                row.Kind == RepairCycleHandler.JobKind).ToArrayAsync(cancellation);
            if (jobs.Length > 2 || Directory.EnumerateFiles(directory, "positive.repair-*").Count() != jobs.Length)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            foreach (var job in jobs)
            {
                var repair = JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, CandidatePreparationJson)?.Binding
                    ?? throw new DomainException(ErrorCode.SourceChanged);
                var authority = await EfLineageRepairStore.FindAsync(db, project, repair.DelegatedOrigin!.GrantId, cancellation);
                var slot = RepairSlot(authority, repair, job.Id);
                if (job.BindingSha256 != repair.Digest() ||
                    CanonicalJson.Hash(Read("positive.repair-" + slot.Number)) != CanonicalJson.Hash(slot))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }
            }
        }

        private NativeEvaluationBinderPins RequireDiagnosticPins(ActualCandidateReviewPackage original)
        {
            RequireClaim();
            var pins = original.BinderPins;
            var binderHash = CanonicalJson.Hash(new
            {
                Pins = pins,
                original.AdditionalPins,
                CurrentLaunchBridgeSha256 = BoundedHash(Path.Combine(pins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath)),
                Receipts = original.HistoricalReceiptNames,
            }).Value;
            if (binderHash != binding.Preparation.BinderPinsSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            EvaluationBinderPins.RequireFile(pins.NodeExecutable, pins.NodeSha256);
            EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedDiagnosticScript), binding.Preparation.DiagnosticSha256);
            EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedPreflightScript), binding.Preparation.PreflightSha256);
            EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedFrozenBuild), pins.ModulePins[BoundedFrozenBuild]);
            return pins;
        }

        // The same independently pinned source-only diagnostic is required on both exact final
        // candidates. A rejected root package stays on disk; a later child uses its own identity.
        private async Task<BoundedSourceDiagnosticReceipt> DiagnoseAsync(AppDbContext db, ProjectId project,
            VerificationSource source, BoundedGenerationAdmission grant, ActualCandidateReviewPackage original,
            CancellationToken cancellation)
        {
            var pins = RequireDiagnosticPins(original);
            var scope = StaticWebVerificationScope.Preview(source);
            if (scope.Status != "SCOPE_CANDIDATE" || scope.ExecutionEnabled || !source.LatestSource ||
                !Sha256Hex.IsValid(scope.SourceFingerprint) || !Sha256Hex.IsValid(scope.LineageSha256))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var runId = source.State.Run.Id;
            var prefix = grant.Scenario + "." + HexId.Require(runId);
            writer.WriteOnce(prefix + ".source.json", new
            {
                Scope = scope,
                SourceFiles = source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray(),
            });
            var path = Path.Combine(directory, prefix + ".source.json");
            var packageHash = BoundedHash(path);
            var (result, exit) = await RunBoundedDiagnosticAsync(pins, "diagnose", path, scope.SourceFingerprint!, cancellation);
            writer.WriteOnce(prefix + ".diagnostic.json", result);
            diagnosticHashes.Add(runId, BoundedHash(Path.Combine(directory, prefix + ".diagnostic.json")));
            _ = RequireDiagnosticPins(original);
            if (BoundedHash(path) != packageHash)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
            if (exit == 2 && Field(result, "disposition") == "SOURCE_CONTRACT_VIOLATIONS" &&
                Field(result, "version") == BoundedSourceDiagnostic.Version &&
                Field(result, "classification") == "SOURCE_ONLY_CONTRACT_DIAGNOSTIC" &&
                Field(result, "sourceSha256") == scope.SourceFingerprint && Field(result, "packageSha256") == packageHash &&
                result.GetProperty("buildPreflight").GetProperty("passed").GetBoolean() &&
                new[] { "generatedSourceExecuted", "executionEnabled", "runtimeQualified", "productAccepted", "coverageApproved" }
                    .All(flag => result.GetProperty(flag).ValueKind == JsonValueKind.False))
            {
                throw new D11CorrectiveRequiredException();
            }

            RequireCleanBoundedDiagnostic(result, exit, scope.SourceFingerprint!, packageHash);
            var receipt = new BoundedSourceDiagnosticReceipt(BoundedSourceDiagnostic.Version, project.Value, runId,
                scope.SourceFingerprint!, scope.LineageSha256!, scope.PlanSha256, scope.SpecificationSha256,
                scope.ArchitectureSha256, BoundedSourceDiagnostic.CriteriaSha256(source), grant.CommissionBindingSha256,
                binding.Preparation.DiagnosticSha256, packageHash, CanonicalJson.Hash(result).Value, Field(result, "disposition"));
            await EfBoundedSourceDiagnosticEvidence.RecordAsync(db, project, receipt, cancellation);
            writer.WriteOnce(prefix + ".diagnostic-receipt.json", receipt);
            return receipt;
        }

        // No negative reservation is possible from a successful generation or fabricated completion file alone.
        internal async Task CompletePositiveAsync(AppDbContext db, ProjectId project, string runId,
            ActualCandidateReviewPackage original, CancellationToken cancellation)
        {
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, cancellation);
            var (grant, _) = await RequirePositiveRootAsync(db, source.State, cancellation);
            await RequireRepairFilesAsync(db, project, cancellation);
            var receipt = await DiagnoseAsync(db, project, source, grant, original, cancellation);
            var prefix = "positive." + HexId.Require(runId);
            completion = new(project.Value, runId, receipt.Digest(), receipt.PackageSha256,
                BoundedHash(Path.Combine(directory, prefix + ".diagnostic.json")));
            try
            {
                writer.WriteOnce("positive.complete.json", completion);
                await RequirePositiveAsync(db, cancellation);
            }
            catch
            {
                completion = null;
                throw;
            }
        }

        internal async Task CompleteNegativeAsync(AppDbContext db, ProjectId project, string runId,
            ActualCandidateReviewPackage original, CancellationToken cancellation)
        {
            RequirePositiveReview();
            await RequirePositiveAsync(db, cancellation);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, cancellation);
            var (grant, root) = await RequireRootAsync(db, source.State, "negative-history-persistence", cancellation);
            if (root != runId || project.Value == completion!.ProjectId ||
                await db.Jobs.AnyAsync(row => row.ProjectId == project && row.Kind == RepairCycleHandler.JobKind, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var receipt = await DiagnoseAsync(db, project, source, grant, original, cancellation);
            var reread = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, cancellation);
            if (!reread.SourceDiagnosticCurrent || !receipt.Matches(project, reread))
            {
                throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
            }

            await RequirePositiveAsync(db, cancellation);
            writer.WriteOnce("negative-history-persistence.complete.json", new
            {
                ProjectId = project.Value,
                RunId = runId,
                ReceiptSha256 = receipt.Digest(),
                receipt.PackageSha256,
            });
        }

        private void RequireCompletionFiles()
        {
            RequireClaim();
            if (completion is null || CanonicalJson.Hash(Read("positive.complete.json")) != CanonicalJson.Hash(completion) ||
                BoundedHash(Path.Combine(directory, "positive." + completion.RunId + ".source.json")) != completion.PackageSha256 ||
                BoundedHash(Path.Combine(directory, "positive." + completion.RunId + ".diagnostic.json")) != completion.DiagnosticFileSha256 ||
                CanonicalJson.Hash(Read("positive." + completion.RunId + ".diagnostic-receipt.json")).Value != completion.ReceiptSha256)
            {
                throw new InvalidOperationException("D11 exact positive completion is not current.");
            }
        }

        private async Task RequirePositiveAsync(AppDbContext db, CancellationToken cancellation)
        {
            RequireCompletionFiles();
            var project = ProjectId.Parse(completion!.ProjectId);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, completion.RunId, cancellation);
            _ = await RequirePositiveRootAsync(db, source.State, cancellation, allowCompleted: true);
            await RequireRepairFilesAsync(db, project, cancellation);
            var scope = StaticWebVerificationScope.Preview(source);
            var prefix = "positive." + completion.RunId;
            var package = Read(prefix + ".source.json");
            var receipt = Read(prefix + ".diagnostic-receipt.json").Deserialize<BoundedSourceDiagnosticReceipt>(CandidatePreparationJson)!;
            if (!source.LatestSource || !source.SourceDiagnosticCurrent || scope.ExecutionEnabled ||
                !receipt.Matches(project, source) || receipt.CommissionBindingSha256 != Digest ||
                CanonicalJson.Hash(package.GetProperty("scope")) != CanonicalJson.Hash(scope) ||
                CanonicalJson.Hash(package.GetProperty("sourceFiles")) !=
                CanonicalJson.Hash(source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()))
            {
                throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
            }

            var row = await db.ActivityEvents.AsNoTracking().SingleAsync(item => item.ProjectId == project &&
                item.Kind == "BoundedSourceDiagnosticRecorded" && item.ReferenceId == completion.RunId + ":" + receipt.Digest(), cancellation);
            using var stored = JsonDocument.Parse(row.PayloadJson!);
            if (CanonicalJson.Hash(stored.RootElement).Value != completion.ReceiptSha256)
            {
                throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
            }

            RequireCompletionFiles();
        }
    }

    private static D11ScopedBinding D11FixtureBinding()
    {
        var hash = new string('a', 64);
        var pins = D7FixtureBinding().Preparation.ModelPins;
        var preparation = new D11Preparation(D11Version, D11Draft, D11PreparedCommit, D10Accepted,
            hash, D9Consumed, hash, hash, hash, hash, hash, hash, hash, pins,
            BoundedScenarios.Select(scenario => ReviewD11Scenario(scenario, D7FixtureModel)).ToArray(),
            1, 3, 2, 0, ["app.js", "index.html", "styles.css"]);
        return new(new string('b', 40), preparation, hash, hash);
    }

    private static async Task<(ProjectId Project, ImplementationPlan Plan)> CreateD11PlanAsync(IServiceProvider services,
        ContractAwareScenario scenario, CancellationToken cancellation, string model = D7FixtureModel)
    {
        var project = await services.GetRequiredService<ProjectService>().CreateAsync(new CreateProjectRequest(
            scenario.RequestId, "D11 qualification " + scenario.Scenario, "Source only; independent qualification."), cancellation);
        var (interview, planning, plan) = BuildCandidatePlanning(project.Id, model,
            scenario.Specification, scenario.Outline, DateTimeOffset.UtcNow);
        await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellation);
        db.AddRange(interview.Added);
        db.AddRange(planning.Added);
        await db.SaveChangesAsync(cancellation);
        return (project.Id, plan);
    }

    [Fact]
    public void D11_scoped_claim_refuses_tampering_and_replay()
    {
        var binding = D11FixtureBinding();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d11-" + HexId.New());
        PrivateDataDirectory.Ensure(directory);
        try
        {
            var ledger = new D11ScopedLedger(directory, binding);
            var supplied = JsonSerializer.SerializeToElement(binding, CandidatePreparationJson);
            Assert.Throws<InvalidOperationException>(() => ledger.Claim(supplied, binding.Digest(), "wrong"));
            var changed = binding with { Preparation = binding.Preparation with { MaximumPositiveCorrectiveAdmissions = 3 } };
            Assert.Throws<InvalidOperationException>(() => ledger.Claim(JsonSerializer.SerializeToElement(changed, CandidatePreparationJson),
                changed.Digest(), changed.Confirmation()));
            ledger.Claim(supplied, binding.Digest(), binding.Confirmation());
            Assert.Throws<IOException>(() => new D11ScopedLedger(directory, binding).Claim(supplied, binding.Digest(), binding.Confirmation()));
            var scenario = binding.Preparation.Scenarios[0];
            var plan = BuildCandidatePlanning(ProjectId.Parse(HexId.New()), D7FixtureModel, scenario.Specification,
                scenario.Outline, DateTimeOffset.UnixEpoch).Plan;
            File.AppendAllText(Path.Combine(directory, "commission.claim"), " ");
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(scenario.Scenario, scenario.RequestId, plan));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task D11_scoped_initial_dispatch_is_exact_and_negative_waits_for_positive()
    {
        var binding = D11FixtureBinding();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d11-" + HexId.New());
        var ledger = new D11ScopedLedger(directory, binding);
        try
        {
            using var local = TestHost.Open(qualificationServices: services =>
            {
                services.AddSingleton<IContractAwareAdmissionGate>(ledger);
                services.AddSingleton<ICorrectiveQualificationAdmissionGate>(ledger);
            });
            var positive = binding.Preparation.Scenarios[0];
            var negative = binding.Preparation.Scenarios[1];
            var first = await CreateD11PlanAsync(local.Services, positive, Token);
            var second = await CreateD11PlanAsync(local.Services, negative, Token);
            Assert.NotEqual(first.Project, second.Project);
            var service = local.Services.GetRequiredService<EngineeringService>();
            var request = new StartEngineeringRunRequest(first.Plan.Revision, first.Plan.PlanSha256);
            await Assert.ThrowsAsync<DomainException>(() => service.StartAsync(first.Project, request, Token));
            ledger.Claim(JsonSerializer.SerializeToElement(binding, CandidatePreparationJson), binding.Digest(), binding.Confirmation());
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(positive.Scenario, positive.RequestId, second.Plan));
            var grant = ledger.Reserve(positive.Scenario, positive.RequestId, first.Plan);
            await Assert.ThrowsAsync<DomainException>(() => service.StartAsync(first.Project, request, Token,
                grant with { DraftSha256 = ContractAwareDraftId }));
            local.Chat.EngineerScript.Enqueue((D7FixtureReply(false), null));
            local.Chat.EngineerScript.Enqueue((D7FixtureReply(true), null));
            var run = await service.StartAsync(first.Project, request, Token, grant);
            var job = await local.Services.GetRequiredService<JobRunner>().WaitAsync(run.Run.JobId!.Value, Token);
            Assert.Equal(JobState.Succeeded, job.State);
            Assert.Equal(2, local.Chat.EngineerCalls);
            Assert.True(File.Exists(Path.Combine(directory, "positive.dispatch")));
            Assert.Throws<IOException>(() => ledger.Reserve(positive.Scenario, positive.RequestId, first.Plan));
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
            await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, first.Project, run.Run.Id, Token);
            Assert.True(Sha256Hex.IsValid(source.LineageSha256));
            Assert.False(source.SourceDiagnosticCurrent);
            Assert.False(StaticWebVerificationScope.Preview(source).ExecutionEnabled);
            Assert.False(await db.EngineeringRuns.AnyAsync(row => row.ProjectId == second.Project, Token));
            Assert.Empty(await db.NativePilotAdmissions.ToListAsync(Token));
            Assert.Empty(await db.NativeDispatchObligations.ToListAsync(Token));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(2, true)]
    public async Task D11_scoped_repair_reuses_exact_lineage_and_refuses_excess_or_revoked_authority(int budget, bool revoke)
    {
        var binding = D11FixtureBinding();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d11-" + HexId.New());
        var ledger = new D11ScopedLedger(directory, binding);
        try
        {
            using var local = TestHost.Open(qualificationServices: services =>
            {
                services.AddSingleton<IContractAwareAdmissionGate>(ledger);
                services.AddSingleton<ICorrectiveQualificationAdmissionGate>(ledger);
            });
            var workflow = new VerificationScopeTests(local);
            var positive = binding.Preparation.Scenarios[0];
            var plan = await CreateD11PlanAsync(local.Services, positive, Token);
            ledger.Claim(JsonSerializer.SerializeToElement(binding, CandidatePreparationJson), binding.Digest(), binding.Confirmation());
            var grant = ledger.Reserve(positive.Scenario, positive.RequestId, plan.Plan);
            local.Chat.EngineerScript.Enqueue((D7FixtureReply(false), null));
            local.Chat.EngineerScript.Enqueue((D7FixtureReply(true), null));
            var run = await local.Services.GetRequiredService<EngineeringService>().StartAsync(plan.Project,
                new StartEngineeringRunRequest(plan.Plan.Revision, plan.Plan.PlanSha256), Token, grant);
            var jobs = local.Services.GetRequiredService<JobRunner>();
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(run.Run.JobId!.Value, Token)).State);
            var original = await workflow.ReadSourceAsync(plan.Project, run.Run.Id);
            using var client = local.CreateAuthenticatedClient();
            local.Chat.LeadFileReplies["app.js"] = local.Chat.LeadReply;
            var finding = RepairLeadFinding.Replace("<h1>Notes</h1>", "<title>Fixture</title>", StringComparison.Ordinal)
                .Replace("notes entry page", "calculator title", StringComparison.Ordinal);
            var (session, authority, request) = await workflow.PrepareLineageRepairAsync(plan.Project, run.Run.Id,
                client, budget, finding);
            var html = original.State.Sources.Single(file => file.Path == "index.html");
            local.Chat.EngineerReply = JsonSerializer.Serialize(new
            {
                summary = "Correct the exact reviewed page title.",
                files = new[]
                {
                    new
                    {
                        path = html.Path,
                        purpose = html.Purpose,
                        content = html.Content.Replace("<title>Fixture</title>", "<title>Calculation Journal</title>", StringComparison.Ordinal),
                    },
                },
                verificationNotes = new[] { "Independent source-only recheck required." },
            });
            local.Chat.LineageRecheckReply = """
                {"verdict":"Addressed","rationale":"The exact cited title was replaced and the source contracts are preserved."}
                """;
            var store = local.Services.GetRequiredService<ILineageRepairStore>();
            var gate = new ScriptedChat.ReplyGate();
            if (revoke)
            {
                local.Chat.EngineerGate = gate;
            }

            try
            {
                if (budget > 2)
                {
                    using var refusal = await client.PostAsJsonAsync(LineageUrl(plan.Project, session) + "/admit", request, Token);
                    Assert.Equal(HttpStatusCode.Conflict, refusal.StatusCode);
                    Assert.False(File.Exists(Path.Combine(directory, "positive.repair-1")));
                    Assert.Equal(2, local.Chat.EngineerCalls);
                    return;
                }

                var cycle = await AdmitLineageAsync(client, LineageUrl(plan.Project, session), request);
                if (revoke)
                {
                    await gate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
                    var current = await store.GetAsync(plan.Project, request.GrantId!, Token);
                    Assert.Single(current.Admissions);
                    await store.RevokeAsync(plan.Project, request.GrantId!, new ChangeCollaborationRequest(current.Revision,
                        current.ApprovalSha256, "REVOKE LINEAGE REPAIR " + current.ApprovalSha256), Token);
                    gate.Release.TrySetResult();
                }

                var result = await jobs.WaitAsync(JobId.Parse(cycle.Id), Token).WaitAsync(TestLimits.Stuck, Token);
                Assert.Equal(revoke ? JobState.Failed : JobState.Succeeded, result.State);
                Assert.True(File.Exists(Path.Combine(directory, "positive.repair-1")));
                await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
                Assert.Equal(revoke ? 0 : 1, await db.EngineeringSourceWrites.CountAsync(row => row.RunId == cycle.RunId, Token));
                if (!revoke)
                {
                    var final = await AwaitLineageStateAsync(store, plan.Project, request.GrantId!,
                        view => view.Convergence?.State == "StaticConcernsAddressed");
                    Assert.Equal(authority.ApprovalSha256, final.ApprovalSha256);
                    Assert.Equal(cycle.RunId, Assert.Single(final.Admissions).ChildRunId);
                    var child = await EfEngineeringVerificationReader.ReadAsync(db, plan.Project, cycle.RunId, Token);
                    Assert.False(child.SourceDiagnosticCurrent);
                    Assert.NotEqual(original.LineageSha256, child.LineageSha256);
                    // Synthetic receipt tests only the durable readback boundary; it never opens the
                    // ledger's independent frozen-diagnostic completion or the negative scenario.
                    var hash = new string('d', 64);
                    var scope = StaticWebVerificationScope.Preview(child);
                    var receipt = new BoundedSourceDiagnosticReceipt(BoundedSourceDiagnostic.Version, plan.Project.Value,
                        cycle.RunId, scope.SourceFingerprint!, scope.LineageSha256!, scope.PlanSha256,
                        scope.SpecificationSha256, scope.ArchitectureSha256, BoundedSourceDiagnostic.CriteriaSha256(child),
                        grant.CommissionBindingSha256, hash, hash, hash, "NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS");
                    await Assert.ThrowsAsync<DomainException>(() => EfBoundedSourceDiagnosticEvidence.RecordAsync(db, plan.Project,
                        receipt with { RunId = run.Run.Id }, Token));
                    await EfBoundedSourceDiagnosticEvidence.RecordAsync(db, plan.Project, receipt, Token);
                    Assert.True((await EfEngineeringVerificationReader.ReadAsync(db, plan.Project, cycle.RunId, Token)).SourceDiagnosticCurrent);
                    Assert.False(StaticWebVerificationScope.Preview(child).ExecutionEnabled);
                    var negative = binding.Preparation.Scenarios[1];
                    var negativePlan = await CreateD11PlanAsync(local.Services, negative, Token);
                    Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, negativePlan.Plan));
                }
            }
            finally
            {
                gate.Release.TrySetResult();
                local.Chat.EngineerGate = null;
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task D11_owner_read_only_scoped_binding()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D11_SCOPED_PREPARE") != "1")
        {
            Assert.Skip("Explicit owner-local scoped preparation; no commissioning.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing D11 scoped preparation input: " + key);
        var commit = Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var binding = await ReadD11ScopedBindingAsync(commit, Required("CA_V8_D11_PREPARATION_EVIDENCE"),
            Required("CA_V8_REPO"), Token);
        var report = Path.GetFullPath(Required("CA_V8_REPORT"));
        Assert.False(Directory.Exists(Path.GetDirectoryName(report)!));
        PrivateDataDirectory.Ensure(Path.GetDirectoryName(report)!);
        await using var output = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(output, new
        {
            commit,
            version = D11Version,
            phase = "Prepare",
            stage = "AwaitingSeparateCommissioningImplementationAndAuthorization",
            passed = true,
            binding,
            bindingSha256 = binding.Digest(),
            historicalEvidenceReadbackPassed = true,
            environmentalPreflightPassed = true,
            cohortCommissioned = false,
            actualInferenceRequested = false,
            generatedSourceExecuted = false,
            executionEnabled = false,
            coverageApproved = false,
            runtimeQualified = false,
            productAccepted = false,
            generationAdmissionEnabled = false,
            correctiveAdmissionEnabled = false,
        }, CandidatePreparationJson, Token);
    }

    private static async Task<D11ScopedBinding> ReadD11ScopedBindingAsync(string commit, string validationInput,
        string repository, CancellationToken cancellation, bool requireUnconsumed = true)
    {
        var validationPath = Path.GetFullPath(validationInput);
        var validationHash = BoundedHash(validationPath);
        var validation = await ReadValidationAsync(validationPath, cancellation);
        RequireModelFreeValidation(validation, D11PreparedCommit, "V8_D11_PREPARATION_FOUNDATION_PASS",
            ["format", "build", "corrective-preparation", "backend", "ef", "owner-read-only-corrective-preparation"]);
        var reviewPath = Path.GetFullPath(Field(validation, "privateReview"));
        var reviewHash = BoundedHash(reviewPath);
        var review = await ReadBoundedJsonAsync(reviewPath, cancellation);
        Assert.Equal(D11PreparedCommit, Field(review, "commit"));
        Assert.Equal(D11Version, Field(review, "version"));
        Assert.Equal("Prepare", Field(review, "phase"));
        Assert.Equal("AwaitingScopedAdapterImplementation", Field(review, "stage"));
        Assert.True(review.GetProperty("passed").GetBoolean());
        foreach (var flag in new[] { "cohortCommissioned", "actualInferenceRequested", "generatedSourceExecuted",
            "executionEnabled", "coverageApproved", "runtimeQualified", "productAccepted", "generationAdmissionEnabled",
            "correctiveAdmissionEnabled" })
        {
            Assert.False(review.GetProperty(flag).GetBoolean());
        }

        var preparation = review.GetProperty("binding").Deserialize<D11Preparation>(CandidatePreparationJson)!;
        Assert.Equal(Field(validation, "bindingSha256"), preparation.Digest());
        RequireD11Exact(preparation, review.GetProperty("binding"), Field(review, "bindingSha256"));
        Assert.Equal(D11Draft, preparation.DraftId);
        Assert.Equal(D11Version, preparation.Version);
        Assert.Equal(D11PreparedCommit, preparation.Commit);
        Assert.Equal(D10Accepted, preparation.D10Commit);
        Assert.Equal(D9Consumed, preparation.ConsumedD9Binding);
        Assert.Equal(1, preparation.MaximumInitialGenerationsPerScenario);
        Assert.Equal(3, preparation.MaximumModelAttemptsPerTask);
        Assert.Equal(2, preparation.MaximumPositiveCorrectiveAdmissions);
        Assert.Equal(0, preparation.MaximumNegativeCorrectiveAdmissions);
        Assert.Equal(EfCorrectiveQualificationEvidence.AllowedPaths, preparation.ProposedPaths);
        Assert.Equal(CanonicalJson.Hash(BoundedScenarios.Select(scenario =>
            ReviewD11Scenario(scenario, Field(preparation.ModelPins, "coder"))).ToArray()), CanonicalJson.Hash(preparation.Scenarios));

        var localRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var oldRoot = Path.Combine(localRoot, "CodingAssistant-V8-ContractAwareCohort");
        var d9 = D9LedgerPath(Path.Combine(oldRoot, ContractAwareDraftId));
        var d4 = Path.Combine(localRoot, "CodingAssistant-V8-BoundedCohort", BoundedDraftHash);
        string Snapshot(string directory, string[] names)
        {
            Assert.Equal(names.Order(StringComparer.Ordinal), Directory.EnumerateFileSystemEntries(directory)
                .Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal));
            foreach (var name in names)
            {
                PrivateDataDirectory.ValidateFile(Path.Combine(directory, name));
            }

            return CanonicalJson.Hash(names.Select(name => new { Name = name, Sha256 = BoundedHash(Path.Combine(directory, name)) }).ToArray()).Value;
        }

        string D4Snapshot() => Snapshot(d4, ["commission.claim", "positive.admission", "positive.run",
            "positive.job-result", "positive.source.json", "positive.diagnostic.json"]);
        string D8Snapshot() => Snapshot(Path.Combine(oldRoot, ContractAwareDraftId), ["commission.claim", "validated-preview.json"]);
        string D9Snapshot() => Snapshot(d9, ["commission.claim", "positive.admission", "positive.diagnostic.json", "positive.dispatch",
            "positive.host-admission", "positive.job-result", "positive.run", "positive.source.json", "validated-preview.json"]);
        void RequireHistoricalHashes()
        {
            Assert.Equal(preparation.D4LedgerSha256, D4Snapshot());
            Assert.Equal(preparation.D8LedgerSha256, D8Snapshot());
            Assert.Equal(preparation.D9LedgerSha256, D9Snapshot());
            Assert.Equal(validationHash, BoundedHash(validationPath));
            Assert.Equal(reviewHash, BoundedHash(reviewPath));
        }

        RequireHistoricalHashes();
        var historical = (await ReadBoundedJsonAsync(Path.Combine(d9, "commission.claim"), cancellation)).GetProperty("binding");
        Assert.Equal(D9Consumed, CanonicalJson.Hash(historical).Value);
        Assert.Equal(CanonicalJson.Hash(preparation.ModelPins), CanonicalJson.Hash(historical.GetProperty("effectiveModelPins")));
        var prior = historical.GetProperty("prior").Deserialize<D7CommissionBinding>(CandidatePreparationJson)!;
        var effective = prior with { Preparation = prior.Preparation with { ModelPins = preparation.ModelPins } };
        var package = await ReadBoundedJsonAsync(Path.Combine(d9, "positive.source.json"), cancellation);
        var admission = await ReadBoundedJsonAsync(Path.Combine(d9, "positive.admission"), cancellation);
        var run = await ReadBoundedJsonAsync(Path.Combine(d9, "positive.run"), cancellation);
        Assert.Equal(preparation.D9ReadbackSha256, await ReadD11HistoricalRunAsync(package, effective, admission, run, cancellation));
        var original = (await ReadBoundedJsonAsync(Path.Combine(OriginalWorkspace, "positive.review.json"), cancellation))
            .Deserialize<ActualCandidateReviewPackage>(CandidatePreparationJson)!;
        var pins = original.BinderPins;
        Assert.Equal(Path.GetFullPath(repository), pins.RepositoryRoot);
        Assert.Equal(preparation.BinderPinsSha256, CanonicalJson.Hash(new
        {
            Pins = pins,
            original.AdditionalPins,
            CurrentLaunchBridgeSha256 = BoundedHash(Path.Combine(pins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath)),
            Receipts = original.HistoricalReceiptNames,
        }).Value);
        EvaluationBinderPins.RequireFile(pins.NodeExecutable, pins.NodeSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedDiagnosticScript), preparation.DiagnosticSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedPreflightScript), preparation.PreflightSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedFrozenBuild), pins.ModulePins[BoundedFrozenBuild]);
        await RequireCommissioningModelsAsync(preparation.ModelPins, new ModelDefaults(), new OllamaModelCatalog(), cancellation);
        RequireHistoricalHashes();
        var privateLedger = Path.Combine(localRoot, "CodingAssistant-V8-CorrectiveCohort", D11Draft);
        if (requireUnconsumed)
        {
            Assert.False(Directory.Exists(privateLedger) && Directory.EnumerateFileSystemEntries(privateLedger).Any());
        }
        return new D11ScopedBinding(commit, preparation, reviewHash, validationHash);
    }
}
