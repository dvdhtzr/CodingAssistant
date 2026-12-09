using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D11FrozenAcceptedCommit = "b47de1e94a96cb994a352cbfb04bd33a03777ea9";

    private sealed record D11RolePin(AgentRole Role, AgentPurpose Purpose, string Model, string Digest);

    private static D11RolePin[] D11RolePins(JsonElement pins, string technicalLead, string technicalLeadDigest)
    {
        var roles = new[]
        {
            new D11RolePin(AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer, Field(pins, "coder"), Field(pins, "coderDigest")),
            new D11RolePin(AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, technicalLead, technicalLeadDigest),
            new D11RolePin(AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, Field(pins, "reviewer"), Field(pins, "reviewerDigest")),
            new D11RolePin(AgentRole.QaEngineer, AgentPurpose.QaEngineer, Field(pins, "qa"), Field(pins, "qaDigest")),
        };
        if (roles.Any(role => !ModelName.IsValidLocal(role.Model) || !Sha256Hex.IsValid(role.Digest)))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return roles;
    }

    // Host-only decorator over the existing durable receipt-bound invoker. No registration
    // in the ordinary host. The caller must recapture the active commission and environment
    // in requireCurrent, including the exact admitted scenario project. All purposes outside
    // the four explicit source-only roles are refused before the provider is contacted.
    private sealed class D11PinnedInvoker(IReceiptBoundAgentInvoker inner, IReadOnlyList<D11RolePin> pins,
        Func<AgentCall, CancellationToken, Task> requireCurrent) : IAgentInvoker, IReceiptBoundAgentInvoker
    {
        public async Task<string> InvokeAsync(AgentCall call, CancellationToken cancellation) =>
            (await InvokeCoreAsync(call, call.ExpectedModelDigest, cancellation, call.RequireCurrentAsync)).Text;

        public Task<AcceptedAgentReply> InvokeBoundAsync(AgentCall call, string expectedModelDigest,
            CancellationToken cancellation, Func<CancellationToken, Task>? current = null) =>
            InvokeCoreAsync(call, expectedModelDigest, cancellation, current);

        private async Task<AcceptedAgentReply> InvokeCoreAsync(AgentCall call, string? expected,
            CancellationToken cancellation, Func<CancellationToken, Task>? current)
        {
            var pin = pins.SingleOrDefault(item => item.Role == call.Role && item.Purpose == call.Purpose);
            if (pin is null || pin.Model != call.Model ||
                (expected is not null && expected != pin.Digest) ||
                (call.ExpectedModelDigest is not null && call.ExpectedModelDigest != pin.Digest))
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            async Task CheckAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                await requireCurrent(call, token);
                if (call.RequireCurrentAsync is { } original)
                {
                    await original(token);
                }

                if (current is not null && current != call.RequireCurrentAsync)
                {
                    await current(token);
                }
            }

            // Check before lease admission, again immediately before inference through
            // the existing invoker, and before any caller can consume the returned reply.
            await requireCurrent(call, cancellation);
            var reply = await inner.InvokeBoundAsync(call with { ExpectedModelDigest = pin.Digest }, pin.Digest,
                cancellation, CheckAsync);
            if (reply.ModelDigest != pin.Digest || !HexId.IsValid(reply.LeaseId) ||
                reply.ResponseSha256 != Sha256Hex.Of(reply.Text).Value)
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            await requireCurrent(call, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return reply;
        }
    }

    private sealed class D11ReceiptInvokerFixture : IReceiptBoundAgentInvoker
    {
        internal int Calls { get; private set; }
        internal bool ChangeDigest { get; set; }
        internal Func<Task>? AfterProvider { get; set; }

        public async Task<AcceptedAgentReply> InvokeBoundAsync(AgentCall call, string expectedModelDigest,
            CancellationToken cancellation, Func<CancellationToken, Task>? requireCurrent = null)
        {
            Assert.Equal(expectedModelDigest, call.ExpectedModelDigest);
            Assert.NotNull(requireCurrent);
            await requireCurrent!(cancellation);
            Calls++;
            if (AfterProvider is not null)
            {
                await AfterProvider();
            }

            return new("fixture reply", HexId.New(), ChangeDigest ? new string('f', 64) : expectedModelDigest,
                Sha256Hex.Of("fixture reply").Value);
        }
    }

    [Fact]
    public async Task D11_commission_role_pins_refuse_wrong_purpose_model_digest_and_stale_environment()
    {
        var fixture = D11FixtureBinding();
        var pins = D11RolePins(fixture.Preparation.ModelPins, D7FixtureModel, Field(fixture.Preparation.ModelPins, "coderDigest"));
        var inner = new D11ReceiptInvokerFixture();
        var allowedProject = ProjectId.Parse(HexId.New());
        var current = true;
        var checks = 0;
        var invoker = new D11PinnedInvoker(inner, pins, (call, token) =>
        {
            token.ThrowIfCancellationRequested();
            checks++;
            if (!current || call.ProjectId != allowedProject)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            return Task.CompletedTask;
        });
        foreach (var pin in pins)
        {
            var call = new AgentCall(allowedProject, pin.Role, pin.Purpose, pin.Model, HexId.New(), null, "fixture", []);
            Assert.Equal("fixture reply", await invoker.InvokeAsync(call, Token));
            Assert.Equal(pin.Digest, (await invoker.InvokeBoundAsync(call, pin.Digest, Token)).ModelDigest);
        }

        Assert.Equal(8, inner.Calls);
        Assert.Equal(24, checks);
        var engineer = pins[0];
        var request = new AgentCall(allowedProject, engineer.Role, engineer.Purpose, engineer.Model, HexId.New(), null, "fixture", []);
        await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(request with { Purpose = AgentPurpose.Interview }, Token));
        await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(request with { Model = "other:latest" }, Token));
        await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(request with { ProjectId = ProjectId.Parse(HexId.New()) }, Token));
        await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeBoundAsync(request, new string('e', 64), Token));
        Assert.Equal(8, inner.Calls);
        inner.ChangeDigest = true;
        await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(request, Token));
        inner.ChangeDigest = false;
        inner.AfterProvider = () =>
        {
            current = false;
            return Task.CompletedTask;
        };
        await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(request, Token));
        Assert.Equal(10, inner.Calls);
        await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(request, Token));
        Assert.Equal(10, inner.Calls);
    }

    private sealed record D11SourceRevision(string RunId, string? ParentRunId, string SourceSha256,
        IReadOnlyList<ActualCandidateSourceReceipt> Receipts);

    private sealed record D11CandidatePackage(string Version, string CommissionSha256, string Scenario, string ExpectedOutcome,
        string[] DeliberateFailureCriteria, string ProjectId, string RootRunId, string FinalRunId,
        StaticWebVerificationScopePreview Scope, string ArchiveSha256, string ArchiveBindingSha256,
        string DiagnosticReceiptSha256, IReadOnlyList<D11SourceRevision> Revisions,
        IReadOnlyList<EngineeringSourceFile> SourceFiles, BehavioralCoveragePreviewRequest MappingRequest,
        BehavioralMappingProposal Mapping)
    {
        public bool ExecutionEnabled => false;
        public bool MappingApproved => false;
        public bool RuntimeQualified => false;
        public bool ProductAccepted => false;
    }

    private static async Task<D11CandidatePackage> CaptureD11CandidateAsync(IServiceProvider services,
        D11ScopedBinding binding, ContractAwareScenario scenario, ProjectId project, string runId, CancellationToken token)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var model = Field(binding.Preparation.ModelPins, "coder");
        var digest = Field(binding.Preparation.ModelPins, "coderDigest");

        async Task<(StaticWebVerificationScopePreview Scope, string Root, BoundedSourceDiagnosticReceipt Receipt,
            D11SourceRevision[] Revisions, EngineeringSourceFile[] Files, StaticWebSourceArchive Archive)> ReadAsync()
        {
            await using var db = await contexts.CreateDbContextAsync(token);
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, token);
            var scope = StaticWebVerificationScope.Preview(source);
            Assert.True(source.SourceDiagnosticCurrent);
            Assert.True(source.LatestSource);
            Assert.Equal("SCOPE_CANDIDATE", scope.Status);
            Assert.False(scope.ExecutionEnabled);
            Assert.Equal(scenario.Specification, source.State.Planning.Specification!.Content);
            Assert.Equal(scenario.OutlineSha256, CanonicalJson.Hash(source.State.Planning.LatestPlan!.Outline).Value);
            var (grant, root) = await EfCorrectiveQualificationEvidence.RequireInitialAsync(db, project, source.State, token);
            Assert.Equal(binding.Digest(), grant.CommissionBindingSha256);
            Assert.Equal(scenario.Scenario, grant.Scenario);
            Assert.Equal(scenario.RequestId, grant.RequestId);

            var row = await db.ActivityEvents.AsNoTracking().SingleAsync(item => item.ProjectId == project &&
                item.Kind == "BoundedSourceDiagnosticRecorded" && item.ReferenceId != null &&
                item.ReferenceId.StartsWith(runId + ":"), token);
            var receipt = JsonSerializer.Deserialize<BoundedSourceDiagnosticReceipt>(row.PayloadJson!, CandidatePreparationJson)!;
            Assert.True(receipt.Matches(project, source));
            Assert.Equal(binding.Preparation.DiagnosticSha256, receipt.DiagnosticSha256);
            Assert.Equal(binding.Digest(), receipt.CommissionBindingSha256);

            var revisions = new List<D11SourceRevision>();
            var cursor = runId;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                Assert.True(seen.Add(cursor));
                Assert.InRange(seen.Count, 1, scenario.Scenario == "positive" ? 3 : 1);
                var current = await EfEngineeringVerificationReader.ReadAsync(db, project, cursor, token, includeSourceDiagnostic: false);
                Assert.True(Sha256Hex.IsValid(current.LineageSha256));
                Assert.Equal(model, current.State.Run.Model);
                var inheritance = await db.EngineeringSourceInheritance.AsNoTracking().SingleOrDefaultAsync(item => item.RunId == cursor, token);
                var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(item => item.RunId == cursor)
                    .OrderBy(item => item.Sequence).ToArrayAsync(token);
                Assert.Equal(inheritance is null ? 2 : 1, writes.Length);
                var receipts = new List<ActualCandidateSourceReceipt>();
                foreach (var write in writes)
                {
                    var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(item =>
                        item.RunId == cursor && item.LeaseId == write.LeaseId, token);
                    var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(item =>
                        item.ProjectId == project && item.Id == write.LeaseId, token);
                    Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
                    Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                    Assert.Equal(model, lease.Model);
                    Assert.Equal(digest, lease.ModelDigest);
                    Assert.Equal(scope.PlanSha256, proof.PlanSha256);
                    Assert.Equal(EngineeringRunState.ReferenceFor(cursor, proof.WorkItemId), lease.ReferenceId);
                    Assert.Equal(write.BeforeSourceSha256, proof.BeforeSourceSha256);
                    Assert.Equal(write.AfterSourceSha256, proof.AfterSourceSha256);
                    Assert.Equal(write.BeforeSourceSha256, lease.SourceSha256);
                    Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
                    Assert.True(Sha256Hex.IsValid(proof.ChangesSha256));
                    receipts.Add(new(write.Sequence, proof.WorkItemId, lease.Id, lease.Model, digest,
                        lease.ResponseSha256!, write.BeforeSourceSha256, write.AfterSourceSha256, proof.ChangesSha256));
                }

                Assert.Equal(current.State.SourceFingerprint(), receipts[^1].AfterSourceSha256);
                Assert.Equal(inheritance?.SourceSha256 ?? SourceFingerprints.OfAny([]), receipts[0].BeforeSourceSha256);
                for (var index = 1; index < receipts.Count; index++)
                {
                    Assert.Equal(receipts[index - 1].AfterSourceSha256, receipts[index].BeforeSourceSha256);
                }

                revisions.Add(new(cursor, inheritance?.ParentRunId, current.State.SourceFingerprint(), receipts));
                if (inheritance is null)
                {
                    Assert.Equal(root, cursor);
                    break;
                }

                Assert.Equal(SourceInheritanceKind.Repair, inheritance.Kind);
                cursor = inheritance.ParentRunId;
            }

            revisions.Reverse();
            Assert.Equal(revisions.SelectMany(item => item.Receipts).Count(),
                revisions.SelectMany(item => item.Receipts).Select(item => item.LeaseId).Distinct(StringComparer.Ordinal).Count());
            Assert.False(await db.ActivityEvents.AnyAsync(item => item.ProjectId == project && item.Kind == "BehavioralMappingApproved", token));
            Assert.False(await db.NativePilotAdmissions.AnyAsync(token));
            Assert.False(await db.NativeDispatchObligations.AnyAsync(token));
            var archive = StaticWebSourceArchive.Build(source, scope.ReviewBindingSha256!);
            await transaction.CommitAsync(token);
            return (scope, root, receipt, revisions.ToArray(), source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray(), archive);
        }

        var first = await ReadAsync();
        var mappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var review = new BehavioralReviewRequest(runId, first.Scope.SourceFingerprint!, first.Scope.LineageSha256, mappings);
        var obligations = mappings.Select((mapping, index) =>
            new BehavioralCriterionObligations(mapping.CriterionId, [new(mapping.Cases[0], ExpectedAssertionOperations[index])])).ToArray();
        var request = new BehavioralCoveragePreviewRequest(review, obligations);
        var store = services.GetRequiredService<IBehavioralMappingStore>();
        var mapping = await store.PrepareAsync(project, request, token);
        Assert.True(mapping.Preview.StaticSequencesMatch);
        Assert.Equal(7, mapping.Criteria.Count);
        Assert.False(mapping.CoverageAuthorized);
        Assert.False(mapping.Preview.MappingApproved);
        Assert.Equal(runId, mapping.Binding.RunId);
        Assert.Equal(first.Scope.SourceFingerprint, mapping.Binding.SourceSha256);
        Assert.Equal(first.Scope.LineageSha256, mapping.Binding.LineageSha256);
        Assert.Equal(mapping.ApprovalSha256, (await store.PrepareAsync(project, request, token)).ApprovalSha256);
        var second = await ReadAsync();
        Assert.Equal(CanonicalJson.Hash(first.Scope), CanonicalJson.Hash(second.Scope));
        Assert.Equal(first.Receipt.Digest(), second.Receipt.Digest());
        Assert.Equal(CanonicalJson.Hash(first.Revisions), CanonicalJson.Hash(second.Revisions));
        Assert.Equal(first.Archive.ArchiveSha256, second.Archive.ArchiveSha256);
        return new("v8-d11-final-source-review-v1", binding.Digest(), scenario.Scenario, scenario.ExpectedOutcome,
            scenario.DeliberateFailureCriteria, project.Value, first.Root, runId, first.Scope,
            first.Archive.ArchiveSha256, first.Archive.BindingSha256, first.Receipt.Digest(),
            first.Revisions, first.Files, request, mapping);
    }

    // The same orchestration can be called with scripted or receipt-bound local agents. It
    // never manufactures findings or classifications and cannot approve outside the exact
    // diagnostic-derived paths and the already consumed commission's two-child envelope.
    // An actual commissioning entrypoint must explicitly authorize this derivation policy.
    private async Task<string> D11ConvergePositiveAsync(D11ScopedLedger ledger, ProjectId project,
        string root, CancellationToken cancellation)
    {
        var services = host.Services;
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        string[] paths;
        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        {
            paths = await ledger.RequireCorrectivePathsAsync(db, project, root, cancellation);
        }

        using var client = host.CreateAuthenticatedClient();
        var session = await StartCollaborationAsync(client, project, root, repair: true);
        var jobs = services.GetRequiredService<JobRunner>();
        using var admitted = await client.PostAsJsonAsync(LeadUrl(project), await LeadRequestAsync(project, root), cancellation);
        admitted.EnsureSuccessStatusCode();
        var lead = (await admitted.Content.ReadFromJsonAsync<LeadReviewView>(cancellationToken: cancellation))!;
        Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(lead.Id), cancellation)).State);
        var proposal = await ProposeRepairAsync(project, client, new CreateRepairProposalRequest(null, lead.Id));
        var findings = proposal.Snapshot.Findings;
        if (findings.Count == 0 || !findings.Select(item => item.Reference.Path).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).SequenceEqual(paths, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        foreach (var finding in findings)
        {
            var triage = await PostTriageAsync(client, TriageUrl(project, session), new StartDelegatedTriageRequest(
                HexId.New(), session.Revision, session.BindingSha256, proposal.Id, proposal.ProposalSha256,
                proposal.TriageSha256, proposal.Revision, finding.Reference.Path, finding.Reference.FindingIndex));
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(triage.Id), cancellation)).State);
            proposal = (await client.GetFromJsonAsync<RepairProposalView>(
                ProposalUrl(project) + "/" + proposal.Id + "/triage", cancellation))!;
        }

        if (proposal.Decisions.Count != findings.Count || proposal.Decisions.Any(item =>
            item.Classification != "ImplementationDefect" || item.Delegated is null) ||
            !proposal.CandidatePaths.Order(StringComparer.Ordinal).SequenceEqual(paths, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        // No additional concerns or scope expansion can be authorized by this envelope.
        var request = new LineageRepairRequest(HexId.New(), proposal.Id, proposal.ProposalSha256,
            proposal.TriageSha256, proposal.Revision, paths, 2);
        var lineages = services.GetRequiredService<ILineageRepairStore>();
        var preview = await lineages.PreviewAsync(project, session.Id, request, cancellation);
        Assert.Equal(preview.Approval.Digest(), preview.ApprovalSha256);
        var authority = await lineages.ApproveAsync(project, session.Id, request with
        {
            ApprovalSha256 = preview.ApprovalSha256,
            Confirmation = "AUTHORIZE LINEAGE REPAIR " + preview.ApprovalSha256,
        }, cancellation);
        Assert.True(authority.CanAdmitFirstRepair);
        Assert.Empty(authority.Admissions);
        long assignment;
        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        {
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, root, cancellation);
            var task = source.State.Sources.Single(file => file.Path == paths[0]).LastWorkItemId;
            assignment = (await db.EngineeringMessages.SingleAsync(item => item.ProjectId == project &&
                item.RunId == root && item.Kind == EngineeringMessageKind.TaskAssignment && item.WorkItemId == task, cancellation)).Sequence;
        }

        var decision = await PostDecisionAsync(client, DecisionUrl(project, session),
            new StartCollaborationDecisionRequest(HexId.New(), session.Revision, session.BindingSha256, assignment));
        Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(decision.Id), cancellation)).State);
        var cycle = await AdmitLineageAsync(client, LineageUrl(project, session), new DelegatedRepairRequest(
            request.AuthorizationId, authority.ApprovalSha256, decision.Id, proposal.Id, proposal.ProposalSha256,
            proposal.TriageSha256, proposal.Revision, paths, true));
        Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(cycle.Id), cancellation)).State);

        // Existing lineage controller alone may admit the exact second child. A failed or
        // declined continuation, revoked authority, exhausted budget, or ambiguous state is
        // terminal; the caller must not regenerate, reopen the grant or admit the negative.
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var view = await lineages.GetAsync(project, request.AuthorizationId!, cancellation);
            if (!view.Current || view.Refusal is not null || view.RevokedUtc is not null ||
                view.Convergence?.State == "Escalated" || view.Continuation?.State == "Escalated" ||
                view.Admissions.Count > 2)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if (view.Convergence?.State == "StaticConcernsAddressed" && view.Admissions.Count is 1 or 2)
            {
                return view.Admissions[^1].ChildRunId;
            }

            await Task.Delay(100, cancellation);
        }
    }
}
