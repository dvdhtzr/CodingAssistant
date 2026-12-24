using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class ModelNameTests
{
    [Theory]
    [InlineData("qwen2.5-coder:14b")]
    [InlineData("qwen3-coder:30b")]
    [InlineData("gemma4:latest")]
    [InlineData("library/llama3")]
    public void Local_model_names_are_accepted(string name) => Assert.True(ModelName.IsValidLocal(name));

    [Theory]
    [InlineData("gpt-oss:120b-cloud")]
    [InlineData("qwen3:cloud")]
    [InlineData("cloud/qwen3")]
    [InlineData("remote/qwen3")]
    [InlineData("qwen; rm -rf /")]
    [InlineData("-leading-dash")]
    [InlineData("")]
    [InlineData(null)]
    public void Cloud_remote_and_malformed_names_are_rejected(string? name)
    {
        Assert.False(ModelName.IsValidLocal(name));
        Assert.Equal(ErrorCode.InvalidModel, Assert.Throws<DomainException>(() => ModelName.Require(name)).Error);
    }

    [Fact]
    public void Overlong_names_are_rejected() => Assert.False(ModelName.IsValidLocal(new string('a', 161)));
}

public sealed class InferenceLeaseTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static InferenceLease NewLease() =>
        InferenceLease.Start(ProjectId.New(), AgentRole.SoftwareEngineer, "run-1", null, "qwen2.5-coder:14b", Now);

    [Fact]
    public void Lease_starts_active_and_finishes_once()
    {
        var lease = NewLease();
        Assert.Equal(InferenceLeaseState.Active, lease.State);

        lease.Finish(InferenceLeaseState.ResponseAccepted, Now.AddSeconds(5));

        Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
        Assert.Equal(Now.AddSeconds(5), lease.FinishedUtc);
        Assert.Throws<DomainException>(() => lease.Finish(InferenceLeaseState.Stopped, Now));
    }

    [Theory]
    [InlineData("", null, "qwen2.5-coder:14b")]
    [InlineData("ref", "not-a-hash", "qwen2.5-coder:14b")]
    [InlineData("ref", null, "qwen3:cloud")]
    public void Invalid_leases_are_rejected(string reference, string? source, string model)
    {
        Assert.Throws<DomainException>(() =>
            InferenceLease.Start(ProjectId.New(), AgentRole.QaEngineer, reference, source, model, Now));
    }
}

public sealed class AgentRoleModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Product_owner_model_is_not_configurable_per_role()
    {
        var error = Assert.Throws<DomainException>(() =>
            AgentRoleModel.Choose(ProjectId.New(), AgentRole.ProductOwner, "qwen2.5-coder:14b", Now));

        Assert.Equal(ErrorCode.InvalidAgentRole, error.Error);
    }

    [Fact]
    public void Configurable_roles_are_the_five_non_owner_roles()
    {
        Assert.Equal(5, AgentRoleModel.Configurable.Count);
        Assert.DoesNotContain(AgentRole.ProductOwner, AgentRoleModel.Configurable);
    }
}

public sealed class ActivityCatalogTests
{
    [Fact]
    public void Catalog_carries_the_v1_kinds_and_the_job_kinds()
    {
        Assert.Equal(147, ActivityCatalog.All.Count);
        Assert.Equal(ActivityCategory.System, ActivityCatalog.CategoryOf("DocumentationPagesRead"));
        Assert.Equal("Owner read documentation pages from a pinned profile; no page text is in this event",
            ActivityCatalog.LabelOf("DocumentationPagesRead"));
        Assert.Equal(ActivityCategory.System, ActivityCatalog.CategoryOf("DocumentationStagingDiscarded"));
        Assert.Equal(ActivityCategory.System, ActivityCatalog.CategoryOf("DocumentationSelectionRecorded"));
        Assert.Equal("Host selected which approved documentation grounds one purpose, or recorded that none did",
            ActivityCatalog.LabelOf("DocumentationSelectionRecorded"));
        Assert.Equal(ActivityCategory.Diagnostics, ActivityCatalog.CategoryOf("JobNextStepStopped"));
        Assert.Equal(ActivityCategory.Team, ActivityCatalog.CategoryOf("RoleKnowledgeJobAdmitted"));
        Assert.Equal("Owner admitted exact role knowledge for one job", ActivityCatalog.LabelOf("RoleKnowledgeJobAdmitted"));
        Assert.Equal(ActivityCategory.Team, ActivityCatalog.CategoryOf("RoleKnowledgeContextUsed"));
        Assert.Equal(ActivityCategory.Team, ActivityCatalog.CategoryOf("RoleKnowledgeCitation"));
        Assert.Equal("Role knowledge context supplied; not semantic verification", ActivityCatalog.LabelOf("RoleKnowledgeContextUsed"));
        Assert.Equal("Role knowledge citation supplied as reference data", ActivityCatalog.LabelOf("RoleKnowledgeCitation"));
        Assert.Equal(ActivityCategory.Team, ActivityCatalog.CategoryOf("KnowledgeArchitectureContextUsed"));
        Assert.Equal(ActivityCategory.Team, ActivityCatalog.CategoryOf("KnowledgeArchitectureCitation"));
        Assert.Equal(ActivityCategory.Engineering, ActivityCatalog.CategoryOf("BoundedGenerationAdmitted"));
        Assert.Equal(ActivityCategory.Engineering, ActivityCatalog.CategoryOf("BoundedSourceDiagnosticRecorded"));
        Assert.Equal(ActivityCategory.System, ActivityCatalog.CategoryOf("ObservatoryRecordingPolicyChanged"));
        Assert.Equal(ActivityCategory.System, ActivityCatalog.CategoryOf("ObservatoryProtectedReadAdmitted"));
        Assert.Equal(ActivityCategory.Diagnostics, ActivityCatalog.CategoryOf("ObservatoryInvocationObserved"));
        Assert.Equal("Operational invocation observation; not source verification",
            ActivityCatalog.LabelOf("ObservatoryInvocationObserved"));
        Assert.True(ActivityCatalog.IsKnown("ObservatoryArtifactSaved"));
        Assert.Equal(ActivityCategory.Diagnostics, ActivityCatalog.CategoryOf("ObservatoryArtifactSaved"));
        Assert.Equal("Observed artifact saved; not source verification", ActivityCatalog.LabelOf("ObservatoryArtifactSaved"));
        Assert.DoesNotContain("ObservatoryArtifactSaved", ActivityCatalog.HandoffKinds);
        Assert.Equal(ActivityCategory.Team, ActivityCatalog.CategoryOf("RepairFindingClassified"));
        Assert.Equal(ActivityCategory.Diagnostics, ActivityCatalog.CategoryOf("QaReviewCancelled"));
        Assert.Equal("Lead review answer rejected; not saved", ActivityCatalog.LabelOf("LeadReviewOutputRejected"));
        Assert.Equal("Static QA answer rejected; not saved", ActivityCatalog.LabelOf("QaReviewOutputRejected"));
        Assert.Equal("Unproven optional QA quotes left out; findings unchanged", ActivityCatalog.LabelOf("QaReviewEvidenceLeftOut"));
        Assert.Equal(ActivityCategory.Diagnostics, ActivityCatalog.CategoryOf("LeadReviewCancelled"));
        Assert.Equal(ActivityCategory.Engineering, ActivityCatalog.CategoryOf("OllamaRequestStarted"));
        Assert.Equal("Waiting for local inference capacity", ActivityCatalog.LabelOf("OllamaRequestQueued"));
        Assert.All(Enum.GetValues<Jobs.JobState>(), state => Assert.True(ActivityCatalog.IsKnown("Job" + state)));
    }

    [Theory]
    [InlineData("EngineerNativeAtlasAdmitted", "Native read-only Atlas call admitted; result pending")]
    [InlineData("EngineerNativeAtlasCompleted", "Native read-only Atlas result recorded")]
    [InlineData("OllamaNativeToolResponseAccepted", "Native tool request accepted by transport; not a source candidate")]
    public void Native_round_kinds_have_exact_host_owned_labels(string kind, string label)
    {
        Assert.True(ActivityCatalog.IsKnown(kind));
        Assert.Equal(ActivityCategory.Engineering, ActivityCatalog.CategoryOf(kind));
        Assert.Equal(label, ActivityCatalog.LabelOf(kind));
    }

    [Theory]
    [InlineData("McpFixtureGrantApproved", ActivityCategory.System, "Owner approved isolated MCP fixture grant")]
    [InlineData("McpFixtureGrantRevoked", ActivityCategory.System, "Owner revoked isolated MCP fixture grant")]
    [InlineData("McpFixtureInvocationAdmitted", ActivityCategory.Engineering, "Owner admitted exact MCP fixture invocation")]
    [InlineData("McpFixtureDispatchAdmitted", ActivityCategory.Engineering, "Single-use read-only MCP fixture dispatch admitted")]
    [InlineData("McpFixtureResultRecorded", ActivityCategory.Engineering, "MCP fixture result metadata recorded")]
    [InlineData("McpFixtureInvocationCompleted", ActivityCategory.Engineering, "MCP fixture continuation recorded; no source or execution authority")]
    [InlineData("McpFixtureInvocationStopped", ActivityCategory.Diagnostics, "MCP fixture invocation stopped without replay")]
    [InlineData("McpFixtureInvocationInterrupted", ActivityCategory.Diagnostics, "MCP fixture invocation interrupted; no replay")]
    public void Mcp_fixture_kinds_have_exact_host_owned_categories_and_labels(string kind, ActivityCategory category, string label)
    {
        Assert.True(ActivityCatalog.IsKnown(kind));
        Assert.Equal(category, ActivityCatalog.CategoryOf(kind));
        Assert.Equal(label, ActivityCatalog.LabelOf(kind));
    }

    [Theory]
    [InlineData("CoordinationGrantProposed", ActivityCategory.Team, "Owner previewed exact coordination authority; not approved")]
    [InlineData("CoordinationGrantApproved", ActivityCategory.Team, "Owner approved exact bounded coordination authority")]
    [InlineData("CoordinationGrantRevoked", ActivityCategory.Team, "Owner revoked bounded coordination authority")]
    [InlineData("CoordinationGrantCompleted", ActivityCategory.Team, "Bounded planning coordination completed; no execution authorized")]
    [InlineData("CoordinationGrantInterrupted", ActivityCategory.Diagnostics, "Coordination stopped; no automatic replay")]
    [InlineData("CoordinationSourceConfirmed", ActivityCategory.Engineering, "Owner confirmed exact coordinated source-only admission")]
    [InlineData("CoordinationArtifactCommitted", ActivityCategory.Engineering, "Coordinated proposal saved with exact accepted local response; awaiting owner decision")]
    [InlineData("CoordinationProviderLeaseFenced", ActivityCategory.Diagnostics, "Coordinated provider lease fenced; no response adopted")]
    [InlineData("CoordinationSourceTaskCommitted", ActivityCategory.Engineering, "Coordinated source task saved with exact accepted local response")]
    [InlineData("CoordinationSourceCompleted", ActivityCategory.Engineering, "Coordinated source generation completed with exact receipts; not executed")]
    [InlineData("CoordinationLeadReviewReserved", ActivityCategory.Engineering, "Independent Lead review reserved for exact committed source")]
    [InlineData("CoordinationLeadReviewCompleted", ActivityCategory.Engineering, "Independent Lead review completed with exact accepted file receipts; not verified")]
    [InlineData("CoordinationQaReviewReserved", ActivityCategory.Engineering, "Independent QA reserved for exact source and completed Lead review")]
    [InlineData("CoordinationQaReviewCompleted", ActivityCategory.Engineering, "Independent QA completed with exact accepted file receipts; requires testing")]
    [InlineData("CoordinationReviewCandidateValidated", ActivityCategory.Engineering, "Exact independent review assessment validated against accepted response")]
    [InlineData("CoordinationRepairProposalReserved", ActivityCategory.Engineering, "Grounded repair proposal preparation reserved; no repair authorized")]
    [InlineData("CoordinationRepairProposalPrepared", ActivityCategory.Engineering, "Grounded repair proposal saved; requires separate triage and authorization")]
    [InlineData("CoordinationSourcePreparationCompleted", ActivityCategory.Engineering, "Source and static review preparation completed; no execution authorized")]
    public void Coordination_kinds_have_exact_host_owned_categories_and_labels(string kind, ActivityCategory category, string label)
    {
        Assert.True(ActivityCatalog.IsKnown(kind));
        Assert.Equal(category, ActivityCatalog.CategoryOf(kind));
        Assert.Equal(label, ActivityCatalog.LabelOf(kind));
    }

    [Fact]
    public void Every_kind_has_a_label() =>
        Assert.All(ActivityCatalog.All, kind => Assert.False(string.IsNullOrWhiteSpace(ActivityCatalog.LabelOf(kind))));

    [Fact]
    public void Unknown_kinds_cannot_be_recorded()
    {
        Assert.Throws<DomainException>(() => ActivityEvent.Create(ProjectId.New(), "MadeUpKind", DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData("not-a-hash", null)]
    [InlineData(null, "qwen3:cloud")]
    public void Activity_rejects_invalid_hashes_and_models(string? source, string? model)
    {
        Assert.Throws<DomainException>(() => ActivityEvent.Create(ProjectId.New(), "OllamaRequestStarted",
            DateTimeOffset.UtcNow, new ActivityDetails(SourceSha256: source, Model: model)));
    }

    [Fact]
    public void Actors_cover_every_role() =>
        Assert.All(Enum.GetValues<AgentRole>(), role => Assert.Equal(role.ToString(), ActivityActors.From(role).ToString()));
}
