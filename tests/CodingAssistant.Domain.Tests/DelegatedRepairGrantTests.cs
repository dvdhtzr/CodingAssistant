using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed partial class DelegatedRepairGrantTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static (EngineeringRunState Source, CollaborationSession Session, DelegationState Policy) Ready(bool repair = true)
    {
        var planning = PlanningScenario.WithApprovedPlan(Now);
        var run = EngineeringRunState.Admit(planning, PlanningScenario.Model, Now);
        run.StartTask("notes-page", Now);
        run.CompleteTask("notes-page", new("Create the approved notes page.",
            [new("index.html", "Browser entry point", "<!doctype html><p>old</p>")], []), Now);
        run.StartTask("note-storage", Now);
        run.CompleteTask("note-storage", new("Create the approved notes storage.",
            [new("app.js", "Storage logic", "let x = 1;")], []), Now);
        run.Finish(true, null, Now);
        var policy = new DelegationState(planning, []);
        var operations = new List<string> { "SendMessage", "ScheduleWork", "ReviewCode", "ReviewAcceptance" };
        if (repair)
        {
            operations.AddRange(["RequestRepair", "WriteSource"]);
        }

        var revision = policy.Propose(0, run.Run.PlanSha256, operations, Now);
        policy.Approve(revision.Revision, revision.PolicySha256, "APPROVE " + revision.PolicySha256, Now);
        var binding = CollaborationBinding.Capture(run, Sha256Hex.Of("fixture lineage").Value, true, policy);
        return (run, CollaborationSession.Admit(HexId.New(), binding, binding.Digest(), "START " + binding.Digest(), Now), policy);
    }

    [Theory]
    [InlineData("notes-page:1", "<p>old</p>", true)]
    [InlineData("notes-page:1", "<p> old </p>", false)]
    [InlineData("invented:1", "<p>old</p>", false)]
    public void A_saved_Qa_report_never_contains_unproven_evidence(string criterion, string quote, bool saved)
    {
        var (source, session, _) = Ready();
        var binding = new LeadReviewBinding(source.Run.Id, source.Run.PlanSha256, source.Run.SpecificationSha256,
            source.Run.ArchitectureSha256, source.SourceFingerprint(), session.LineageSha256, PlanningScenario.Model,
            Sha256Hex.Of("fixture reviewer").Value);
        var job = Job.Create("review.qa", source.Run.ProjectId, JsonSerializer.Serialize(binding),
            Sha256Hex.Parse(binding.Digest(AgentRole.QaEngineer)), 1, Now);
        var review = LeadReviewRun.Admit(job, binding, Now, AgentRole.QaEngineer);
        var reports = source.Sources.Select(file => new QaReviewFile(file.Path, file.Sha256, HexId.New(), Sha256Hex.Of(file.Path).Value,
            new QaFileAssessment("Static assessment of the file.", [], ["Open the page and create a note."],
                file.Path == "index.html" ? [new QaImplementationEvidence(criterion, quote, "The markup contains the text.")] : [], []))).ToArray();
        if (saved)
        {
            review.CompleteQa(reports, source, Now);
            Assert.Equal(LeadReviewState.Reviewed, review.State);
            return;
        }

        Assert.Throws<DomainException>(() => review.CompleteQa(reports, source, Now));
        Assert.Equal(LeadReviewState.Running, review.State);
    }

    private static RepairProposal Proposal(EngineeringRunState source, CollaborationSession session, bool classify)
    {
        var binding = new LeadReviewBinding(source.Run.Id, source.Run.PlanSha256, source.Run.SpecificationSha256,
            source.Run.ArchitectureSha256, source.SourceFingerprint(), session.LineageSha256, PlanningScenario.Model,
            Sha256Hex.Of("fixture reviewer").Value);
        var job = Job.Create("review.lead", source.Run.ProjectId, JsonSerializer.Serialize(binding), Sha256Hex.Parse(binding.Digest()), 1, Now);
        var review = LeadReviewRun.Admit(job, binding, Now);
        var reports = source.Sources.Select(file => new LeadReviewFile(file.Path, file.Sha256, HexId.New(),
            Sha256Hex.Of(file.Path).Value, file.Path == "index.html"
                ? new LeadFileAssessment("ChangesRequested", "Static review reports a concern.", [
                    new LeadFinding("Major", "Correctness", file.Path, 1, "<p>old</p>", "The notes output is incorrect.",
                        "Replace the stale output.", "Inspect the resulting page."),
                ])
                : new LeadFileAssessment("Approved", "No static concern was identified.", []))).ToArray();
        review.Complete(reports, source.Sources, Now);
        var occurrences = EngineeringIssueProjection.Lead(review.Id.Value, reports, true, true);
        var proposal = RepairProposal.Create(source.Run.ProjectId, review, AgentRole.LeadSoftwareEngineer, source, occurrences, Now);
        if (classify)
        {
            proposal.Classify(proposal.SnapshotSha256, 0, "index.html", 0, "ImplementationDefect",
                "Grounded implementation defect.", Now);
        }

        return proposal;
    }

    private static CommunicationReceipt Request(CollaborationSession session, string kind = "RepairRequested")
    {
        var scope = new CommunicationContext(session.ProjectId, session.RunId, "notes-page", 1, AgentRole.TechnicalLead,
            session.PlanSha256, session.SourceSha256, session.PolicyRevision, session.PolicySha256, HexId.New());
        return new CommunicationReceipt(1, AgentCommunication.Validate(scope,
            new CommunicationDraft("ProductOwner", kind, "Repair only the owner-approved paths.",
                RequestedRole: kind == "RepairRequested" ? AgentRole.SoftwareEngineer.ToString() : null)),
            0, session.Id, session.Revision, HexId.New(), Now);
    }

    [Fact]
    public void Grant_is_exact_parent_one_cycle_and_requires_grounded_classified_scope()
    {
        var (source, session, policy) = Ready();
        var grant = DelegatedRepairGrantBinding.Preview(HexId.New(), session, session.Binding(), policy, source, ["index.html"]);
        var hash = grant.Digest();
        Assert.Equal(1, grant.MaxCycles);
        grant.RequireApproval(hash, "AUTHORIZE REPAIR " + hash);
        Assert.Throws<DomainException>(() => grant.RequireApproval(hash, "START " + hash));
        var proposal = Proposal(source, session, classify: true);
        var decision = Request(session);
        Assert.True(Sha256Hex.IsValid(grant.RequireAdmission(hash, 0, session, session.Binding(), policy, source,
            decision, proposal, ["index.html"])));
        Assert.Throws<DomainException>(() => grant.RequireAdmission(hash, 1, session, session.Binding(), policy, source,
            decision, proposal, ["index.html"]));
        Assert.Throws<DomainException>(() => grant.RequireAdmission(hash, 0, session, session.Binding(), policy, source,
            decision, proposal, ["app.js"]));
        Assert.Throws<DomainException>(() => grant.RequireAdmission(hash, 0, session, session.Binding(), policy, source,
            Request(session, "Recommendation"), proposal, ["index.html"]));
        Assert.Throws<DomainException>(() => grant.RequireAdmission(hash, 0, session, session.Binding(), policy, source,
            decision, Proposal(source, session, classify: false), ["index.html"]));
    }

    [Fact]
    public void Manual_repair_binding_preserves_legacy_canonical_digest()
    {
        var hash = Sha256Hex.Of("fixture").Value;
        var binding = new RepairCycleBinding(HexId.New(), HexId.New(), hash, hash, 1, HexId.New(), hash, hash,
            "LeadSoftwareEngineer", HexId.New(), hash, hash, HexId.New(), hash, hash, hash,
            ["index.html"], PlanningScenario.Model, hash);
        var legacy = new
        {
            binding.ProjectId,
            binding.ProposalId,
            binding.ProposalSha256,
            binding.TriageSha256,
            binding.TriageRevision,
            binding.ReviewId,
            binding.ReviewReportsSha256,
            binding.ReviewBindingSha256,
            binding.Origin,
            binding.ParentRunId,
            binding.ParentSourceSha256,
            binding.ParentLineageSha256,
            binding.ChildRunId,
            binding.PlanSha256,
            binding.SpecificationSha256,
            binding.ArchitectureSha256,
            binding.AuthorizedPaths,
            binding.Model,
            binding.ModelDigest,
        };
        Assert.Equal(CanonicalJson.Hash(legacy).Value, binding.Digest());
    }

    [Fact]
    public void Durable_grant_consumes_once_and_revocation_invalidates_consumed_authority()
    {
        var (source, session, policy) = Ready();
        var binding = DelegatedRepairGrantBinding.Preview(HexId.New(), session, session.Binding(), policy, source, ["index.html"]);
        var hash = binding.Digest();
        var grant = DelegatedRepairAuthorization.Approve(binding, hash, "AUTHORIZE REPAIR " + hash, Now);
        Assert.Equal(hash, grant.Binding().Digest());
        grant.RequireUnused();
        var job = HexId.New();
        var admission = Sha256Hex.Of("exact admission").Value;
        grant.Consume(job, admission, Now.AddSeconds(1));
        grant.RequireConsumed(job, admission);
        Assert.Equal(2, grant.Revision);
        Assert.Throws<DomainException>(() => grant.Consume(HexId.New(), admission, Now.AddSeconds(2)));
        Assert.Throws<DomainException>(() => grant.RequireConsumed(job, Sha256Hex.Of("wrong").Value));
        Assert.Throws<DomainException>(() => grant.Revoke(1, hash, "REVOKE REPAIR " + hash, Now.AddSeconds(2)));
        grant.Revoke(2, hash, "REVOKE REPAIR " + hash, Now.AddSeconds(2));
        Assert.Equal(3, grant.Revision);
        Assert.Equal(job, grant.ConsumedJobId);
        Assert.Throws<DomainException>(() => grant.RequireConsumed(job, admission));
        Assert.Throws<DomainException>(grant.RequireUnused);
    }

    [Fact]
    public void Revoked_unused_grant_cannot_be_consumed()
    {
        var (source, session, policy) = Ready();
        var binding = DelegatedRepairGrantBinding.Preview(HexId.New(), session, session.Binding(), policy, source, ["index.html"]);
        var hash = binding.Digest();
        var grant = DelegatedRepairAuthorization.Approve(binding, hash, "AUTHORIZE REPAIR " + hash, Now);
        grant.Revoke(1, hash, "REVOKE REPAIR " + hash, Now.AddSeconds(1));
        Assert.Null(grant.ConsumedJobId);
        Assert.Throws<DomainException>(() => grant.Consume(HexId.New(), Sha256Hex.Of("admission").Value, Now.AddSeconds(2)));
    }

    [Fact]
    public void Review_only_delegation_cannot_preview_repair_grant()
    {
        var (source, session, policy) = Ready(repair: false);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, Assert.Throws<DomainException>(() =>
            DelegatedRepairGrantBinding.Preview(HexId.New(), session, session.Binding(), policy, source, ["index.html"])).Error);
    }

    [Fact]
    public void Revocation_and_path_expansion_refuse_repair_authority()
    {
        var (source, session, policy) = Ready();
        Assert.Throws<DomainException>(() =>
            DelegatedRepairGrantBinding.Preview(HexId.New(), session, session.Binding(), policy, source, ["new.js"]));
        Assert.Throws<DomainException>(() =>
            DelegatedRepairGrantBinding.Preview(HexId.New(), session, session.Binding(), policy, source, ["INDEX.html"]));
        var grant = DelegatedRepairGrantBinding.Preview(HexId.New(), session, session.Binding(), policy, source, ["index.html"]);
        var proposal = Proposal(source, session, classify: true);
        policy.Revoke(session.PolicyRevision, session.PolicySha256, "REVOKE " + session.PolicySha256);
        Assert.Throws<DomainException>(() => grant.RequireAdmission(grant.Digest(), 0, session, session.Binding(), policy, source,
            Request(session), proposal, ["index.html"]));
    }
}
