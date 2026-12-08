using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class StagedRepairTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Digest = Sha256Hex.Of("model").Value;

    private static EngineeringChangeSet Change(string path, string content) =>
        new("Complete replacement for repair.", [new EngineeringFileChange(path, "Repair source", content)], []);

    private static (EngineeringRunState Parent, EngineeringRunState Child, string Proposal, StagedRepairEvidence[] Stages) Fixture()
    {
        var parent = EngineeringRunState.Admit(PlanningScenario.WithApprovedPlan(Now), PlanningScenario.Model, Now);
        parent.StartTask("notes-page", Now);
        parent.CompleteTask("notes-page", Change("index.html", "<!doctype html><p>old</p><script src=\"app.js\"></script>"), Now);
        parent.StartTask("note-storage", Now);
        parent.CompleteTask("note-storage", Change("app.js", "let x = 1;"), Now);
        parent.Finish(true, null, Now);
        var child = EngineeringRunState.AdmitRepair(parent, parent.Run.Id, parent.SourceFingerprint(), PlanningScenario.Model, Now);
        var proposal = HexId.New();
        var html = Change("index.html", "<!doctype html><p>new</p><script src=\"app.js\"></script>");
        var js = Change("app.js", "let x = 2;");
        var afterHtml = StagedRepairProtocol.Project(child.Sources, "index.html", html).Projected;
        StagedRepairEvidence Stage(int ordinal, string path, EngineeringChangeSet changes, string before)
        {
            var response = Sha256Hex.Of("response " + ordinal).Value;
            return new(new(path, changes, response), new(HexId.New(),
                EngineeringRunState.ReferenceFor(child.Run.Id, StagedRepairProtocol.WorkItem(proposal, ordinal)),
                PlanningScenario.Model, before, Digest, response));
        }

        return (parent, child, proposal, [Stage(1, "index.html", html, child.SourceFingerprint()),
            Stage(2, "app.js", js, SourceFingerprints.Of(afterHtml))]);
    }

    [Fact]
    public void Staged_protocol_is_explicit_in_the_binding_and_legacy_digest_is_unchanged()
    {
        var hash = Sha256Hex.Of("fixture").Value;
        var binding = new RepairCycleBinding("project", "proposal", hash, hash, 2, "review", hash, hash,
            "LeadSoftwareEngineer", "parent", hash, hash, "child", hash, hash, hash,
            ["app.js", "index.html"], PlanningScenario.Model, Digest);
        var legacy = CanonicalJson.Hash(new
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
        }).Value;
        Assert.Equal(legacy, binding.Digest());
        Assert.NotEqual(legacy, (binding with { StagedProtocol = StagedRepairProtocol.Version }).Digest());
        Assert.Equal(new[] { "index.html", "app.js", "styles.css" }, StagedRepairProtocol.OrderedPaths(["styles.css", "app.js", "index.html"]));
    }

    [Fact]
    public void All_staged_replacements_are_applied_with_an_exact_ordered_receipt_chain()
    {
        var (parent, child, proposal, stages) = Fixture();
        var original = parent.SourceFingerprint();
        var loaded = new EngineeringRunState(child.Planning, child.Run, child.Tasks, child.Events, child.Files,
            stages.Select(stage => stage.Lease));
        loaded.CompleteStagedRepair(proposal, original, Digest, ["app.js", "index.html"], stages, Now);
        var writes = loaded.Added.OfType<EngineeringSourceWrite>().ToArray();
        var proofs = loaded.Added.OfType<EngineeringSourceProvenance>().ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Equal(2, proofs.Length);
        Assert.Equal(original, writes[0].BeforeSourceSha256);
        Assert.Equal(writes[0].AfterSourceSha256, writes[1].BeforeSourceSha256);
        Assert.Equal(loaded.SourceFingerprint(), writes[1].AfterSourceSha256);
        Assert.Equal(stages.Select(stage => stage.Lease.LeaseId), writes.Select(write => write.LeaseId));
        Assert.Equal(original, parent.SourceFingerprint());
        Assert.True(loaded.HasReviewableSource);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("reordered")]
    [InlineData("duplicate-lease")]
    [InlineData("wrong-source")]
    [InlineData("wrong-model")]
    [InlineData("wrong-digest")]
    [InlineData("wrong-response")]
    [InlineData("foreign-path")]
    [InlineData("placeholder")]
    [InlineData("missing-asset")]
    [InlineData("interrupted")]
    public void Any_invalid_stage_prevents_all_source_mutation(string control)
    {
        var (parent, child, proposal, stages) = Fixture();
        switch (control)
        {
            case "missing":
                stages = [stages[0]];
                break;
            case "reordered":
                Array.Reverse(stages);
                break;
            case "duplicate-lease":
                stages[1] = stages[1] with { Lease = stages[0].Lease };
                break;
            case "wrong-source":
                stages[1] = stages[1] with { Lease = stages[1].Lease with { SourceSha256 = parent.SourceFingerprint() } };
                break;
            case "wrong-model":
                stages[1] = stages[1] with { Lease = stages[1].Lease with { Model = "other:latest" } };
                break;
            case "wrong-digest":
                stages[1] = stages[1] with { Lease = stages[1].Lease with { ModelDigest = Sha256Hex.Of("other").Value } };
                break;
            case "wrong-response":
                stages[1] = stages[1] with { Reply = stages[1].Reply with { ResponseSha256 = Sha256Hex.Of("other").Value } };
                break;
            case "foreign-path":
                stages[1] = stages[1] with { Reply = stages[1].Reply with { Changes = Change("extra.js", "let x = 2;") } };
                break;
            case "placeholder":
                stages[1] = stages[1] with { Reply = stages[1].Reply with { Changes = Change("app.js", "// Existing logic remains unchanged") } };
                break;
            case "missing-asset":
                var html = Change("index.html", "<!doctype html><script src=\"missing.js\"></script>");
                stages[0] = stages[0] with { Reply = stages[0].Reply with { Changes = html } };
                stages[1] = stages[1] with
                {
                    Lease = stages[1].Lease with
                    {
                        SourceSha256 = SourceFingerprints.Of(StagedRepairProtocol.Project(child.Sources, "index.html", html).Projected),
                    },
                };
                break;
            case "interrupted":
                child.Interrupt(restart: true, Now);
                break;
        }

        var loaded = new EngineeringRunState(child.Planning, child.Run, child.Tasks, child.Events, child.Files,
            stages.Select(stage => stage.Lease));
        Assert.Throws<DomainException>(() => loaded.CompleteStagedRepair(proposal, parent.SourceFingerprint(), Digest,
            ["app.js", "index.html"], stages, Now));
        Assert.Equal(parent.SourceFingerprint(), loaded.SourceFingerprint());
        Assert.Empty(loaded.Added.OfType<EngineeringSourceWrite>());
        Assert.Empty(loaded.Added.OfType<EngineeringSourceProvenance>());
        Assert.False(loaded.HasReviewableSource);
    }
}
