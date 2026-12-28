using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Review;
using CodingAssistant.Domain.Skills;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// The v2 database. Each module contributes its own entity configurations; only that
/// module's repositories use its sets (ADR V2-001 §5, table ownership).
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Project> Projects => Set<Project>();

    public DbSet<KnowledgeEvaluationReportRow> KnowledgeEvaluationReports => Set<KnowledgeEvaluationReportRow>();

    public DbSet<KnowledgeEvaluationPairPlanRow> KnowledgeEvaluationPairPlans => Set<KnowledgeEvaluationPairPlanRow>();

    internal DbSet<KnowledgeSourceVersion> KnowledgeSources => Set<KnowledgeSourceVersion>();

    internal DbSet<McpCapabilityGrant> McpCapabilityGrants => Set<McpCapabilityGrant>();

    public DbSet<Job> Jobs => Set<Job>();

    public DbSet<ActivityEvent> ActivityEvents => Set<ActivityEvent>();

    public DbSet<AgentRoleModel> AgentRoleModels => Set<AgentRoleModel>();

    public DbSet<InferenceLease> InferenceLeases => Set<InferenceLease>();

    public DbSet<InterviewSession> InterviewSessions => Set<InterviewSession>();

    public DbSet<InterviewMessage> InterviewMessages => Set<InterviewMessage>();

    public DbSet<Specification> Specifications => Set<Specification>();

    public DbSet<SkillReviewEvent> SkillReviews => Set<SkillReviewEvent>();

    public DbSet<SkillUse> SkillUses => Set<SkillUse>();

    public DbSet<ArchitectureDecision> ArchitectureDecisions => Set<ArchitectureDecision>();

    public DbSet<ImplementationPlan> ImplementationPlans => Set<ImplementationPlan>();

    public DbSet<DelegationPolicy> DelegationPolicies => Set<DelegationPolicy>();

    internal DbSet<CoordinationGrant> CoordinationGrants => Set<CoordinationGrant>();

    internal DbSet<CoordinationIntent> CoordinationIntents => Set<CoordinationIntent>();

    public DbSet<CollaborationSession> CollaborationSessions => Set<CollaborationSession>();

    public DbSet<DelegatedRepairAuthorization> DelegatedRepairAuthorizations => Set<DelegatedRepairAuthorization>();

    public DbSet<LineageRepairAuthorization> LineageRepairAuthorizations => Set<LineageRepairAuthorization>();

    internal DbSet<LineageCoordinationEpoch> LineageCoordinationEpochs => Set<LineageCoordinationEpoch>();

    internal DbSet<CommunicationRow> AgentCommunications => Set<CommunicationRow>();

    public DbSet<EngineeringRun> EngineeringRuns => Set<EngineeringRun>();

    public DbSet<LeadReviewRun> LeadReviews => Set<LeadReviewRun>();

    public DbSet<RepairProposal> RepairProposals => Set<RepairProposal>();
    public DbSet<RepairRecheck> RepairRechecks => Set<RepairRecheck>();

    public DbSet<IssueDisposition> IssueDispositions => Set<IssueDisposition>();

    public DbSet<WorkPlanRevisionRow> WorkPlanRevisions => Set<WorkPlanRevisionRow>();

    public DbSet<EngineeringRunTask> EngineeringRunTasks => Set<EngineeringRunTask>();

    public DbSet<EngineeringRunEvent> EngineeringRunEvents => Set<EngineeringRunEvent>();

    public DbSet<EngineeringRunFile> EngineeringRunFiles => Set<EngineeringRunFile>();

    public DbSet<EngineeringMessage> EngineeringMessages => Set<EngineeringMessage>();

    public DbSet<AtlasLedgerEntry> AtlasLedger => Set<AtlasLedgerEntry>();

    public DbSet<Domain.Drafts.ProjectDraft> ProjectDrafts => Set<Domain.Drafts.ProjectDraft>();

    public DbSet<Domain.Drafts.ProjectDraftEvent> ProjectDraftEvents => Set<Domain.Drafts.ProjectDraftEvent>();

    public DbSet<Domain.Drafts.ProjectDraftFile> ProjectDraftFiles => Set<Domain.Drafts.ProjectDraftFile>();

    public DbSet<Domain.Drafts.HtmlArtifact> HtmlArtifacts => Set<Domain.Drafts.HtmlArtifact>();

    public DbSet<Domain.Drafts.TaskBuild> TaskBuilds => Set<Domain.Drafts.TaskBuild>();

    public DbSet<Domain.Drafts.TaskBuildEvent> TaskBuildEvents => Set<Domain.Drafts.TaskBuildEvent>();

    public DbSet<M1ControlPlan> M1ControlPlans => Set<M1ControlPlan>();

    public DbSet<M1RunIntent> M1RunIntents => Set<M1RunIntent>();

    public DbSet<M1RunEvent> M1RunEvents => Set<M1RunEvent>();

    public DbSet<WebTestList> WebTestLists => Set<WebTestList>();

    public DbSet<WebTestRun> WebTestRuns => Set<WebTestRun>();

    public DbSet<RepositoryRun> RepositoryRuns => Set<RepositoryRun>();

    public DbSet<SourceSmokeReceipt> SourceSmokeReceipts => Set<SourceSmokeReceipt>();

    public DbSet<NativeEvaluationReview> NativeEvaluationReviews => Set<NativeEvaluationReview>();

    public DbSet<NativeExecutionProposal> NativeExecutionProposals => Set<NativeExecutionProposal>();

    public DbSet<NativePilotAdmission> NativePilotAdmissions => Set<NativePilotAdmission>();

    public DbSet<NativePilotAttempt> NativePilotAttempts => Set<NativePilotAttempt>();

    public DbSet<NativeDispatchObligation> NativeDispatchObligations => Set<NativeDispatchObligation>();

    internal DbSet<NativeCleanupReceipt> NativeCleanupReceipts => Set<NativeCleanupReceipt>();

    internal DbSet<NativeMissingJournalDisposition> NativeMissingJournalDispositions => Set<NativeMissingJournalDisposition>();

    public DbSet<Domain.Atlas.AtlasImport> AtlasImports => Set<Domain.Atlas.AtlasImport>();

    public DbSet<Domain.Atlas.AtlasImportFile> AtlasImportFiles => Set<Domain.Atlas.AtlasImportFile>();

    public DbSet<Domain.Atlas.ProjectGuide> ProjectGuides => Set<Domain.Atlas.ProjectGuide>();

    public DbSet<Domain.Changes.ProjectChange> ProjectChanges => Set<Domain.Changes.ProjectChange>();

    public DbSet<Domain.Reviews.ProjectReview> ProjectReviews => Set<Domain.Reviews.ProjectReview>();

    internal DbSet<Domain.Knowledge.StagedDocumentation> DocumentationStaging =>
        Set<Domain.Knowledge.StagedDocumentation>();

    public DbSet<EngineeringSourceWrite> EngineeringSourceWrites => Set<EngineeringSourceWrite>();

    public DbSet<EngineeringSourceProvenance> EngineeringSourceProvenance => Set<EngineeringSourceProvenance>();

    public DbSet<EngineeringSourceInheritance> EngineeringSourceInheritance => Set<EngineeringSourceInheritance>();

    internal DbSet<ObservatoryPolicyRow> ObservatoryPolicies => Set<ObservatoryPolicyRow>();

    internal DbSet<ObservatoryCaptureRow> ObservatoryCaptures => Set<ObservatoryCaptureRow>();

    internal DbSet<ObservatoryCaptureMetadataRow> ObservatoryCaptureMetadata => Set<ObservatoryCaptureMetadataRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite cannot order or compare DateTimeOffset; store a fixed-width, sortable UTC text form.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTextConverter>();
    }
}
