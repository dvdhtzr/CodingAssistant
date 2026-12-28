using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Benchmark;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Delegation;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.KnowledgeWorkflows;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Review;
using CodingAssistant.Application.Skills;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Application;

public static class ApplicationServices
{
    /// <summary>Registers the application use cases and services.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, ModelDefaults modelDefaults,
        InferenceSchedulerOptions scheduler, JobRunnerOptions jobs)
    {
        services.AddSingleton(modelDefaults);
        services.AddSingleton(scheduler);
        services.AddSingleton(jobs);

        services.AddSingleton<ProjectService>();

        services.AddSingleton<JobRunner>();
        services.AddSingleton<IJobQueue>(provider => provider.GetRequiredService<JobRunner>());
        services.AddSingleton(provider => new Lazy<JobRunner>(provider.GetRequiredService<JobRunner>));
        services.AddSingleton<CoordinationPlanningService>();
        services.AddSingleton<CoordinationSourceAuthorityService>();
        services.AddSingleton<ICoordinationSourceRounds>(provider => provider.GetRequiredService<CoordinationSourceAuthorityService>());
        services.AddSingleton<CoordinationSourceLifecycleService>();
        services.AddSingleton<ICoordinationSourceWake>(provider => provider.GetRequiredService<CoordinationSourceLifecycleService>());
        services.AddSingleton<CoordinationLeadAdmissionService>();
        services.AddSingleton<CoordinationRepairPreparationService>();
        services.AddSingleton<IJobHandler, CoordinationRepairPreparationHandler>();
        services.AddSingleton<ICoordinationPlanningWake>(provider => provider.GetRequiredService<CoordinationPlanningService>());
        services.AddSingleton<IJobHandler, CoordinationPlanningHandler>();

        services.AddSingleton<InferenceScheduler>();
        services.AddSingleton<InferenceGate>();
        services.AddSingleton<BenchmarkHostService>();
        services.AddSingleton<KnowledgeIndexService>();
        services.AddSingleton<KnowledgeRetrievalService>();
        services.AddSingleton<KnowledgeArchitectureService>();
        services.AddSingleton<KnowledgePlanningService>();
        services.AddSingleton<KnowledgeJobPreparation>();
        services.AddSingleton<KnowledgeJobService>();
        services.AddSingleton<DocumentationCurationService>();
        services.AddSingleton<DocumentationSelectionService>();
        services.AddSingleton<RoleModelService>();

        services.AddSingleton<SkillService>();
        services.AddSingleton<DiscoveryService>();
        services.AddSingleton<IInheritedModelSource, DiscoveryInheritedModels>();
        services.AddSingleton<PlanningService>();
        services.AddSingleton<DelegationService>();
        services.AddSingleton<CollaborationService>();
        services.AddSingleton<CollaborationDecisionService>();
        services.AddSingleton<DelegatedReviewService>();
        services.AddSingleton<DelegatedRepairService>();
        services.AddSingleton<LineageRepairService>();
        services.AddSingleton<LineageChildReviewService>();
        services.AddSingleton<LineageChildInvestigationService>();
        services.AddSingleton<LineageContinuationService>();
        services.AddSingleton(provider => new Lazy<LineageContinuationService>(provider.GetRequiredService<LineageContinuationService>));
        services.AddSingleton(provider => new Lazy<LineageChildInvestigationService>(provider.GetRequiredService<LineageChildInvestigationService>));
        services.AddSingleton<ILineageContinuation, LineageReviewContinuation>();
        services.AddSingleton(provider => new Lazy<ILineageContinuation>(provider.GetRequiredService<ILineageContinuation>));
        services.AddSingleton<DelegatedTriageService>();
        services.AddSingleton<IJobHandler, DelegatedTriageHandler>();
        services.AddSingleton(provider => new Lazy<DelegatedReviewService>(provider.GetRequiredService<DelegatedReviewService>));
        services.AddSingleton<IJobHandler, CollaborationDecisionHandler>();
        services.AddSingleton<EngineeringService>();
        services.AddSingleton<LeadReviewService>();
        services.AddSingleton<QaReviewService>();
        services.AddSingleton<RepairProposalService>();
        services.AddSingleton<RepairCycleService>();
        services.AddSingleton<SourceReviewJobRunner>();
        services.AddSingleton<AtlasImportService>();
        services.AddSingleton<ProjectGuideService>();
        services.AddSingleton<IJobHandler, ProjectGuideHandler>();
        services.AddSingleton<Changes.ProjectChangeService>();
        services.AddSingleton<IJobHandler, Changes.ProjectChangeHandler>();
        services.AddSingleton<Reviews.ProjectReviewService>();
        services.AddSingleton<IJobHandler, Reviews.ProjectReviewHandler>();
        services.AddSingleton<DraftService>();
        services.AddSingleton<TaskBuildService>();
        services.AddSingleton<IM1PreviewSource, DisabledM1PreviewSource>();
        services.AddSingleton<M1IntentService>();
        services.AddSingleton<HtmlPreviewService>();
        services.AddSingleton<IJobHandler, DraftHandler>();
        services.AddSingleton<IJobHandler, EngineeringRunHandler>();
        services.AddSingleton<IJobHandler, LeadReviewHandler>();
        services.AddSingleton<IJobHandler, QaReviewHandler>();
        services.AddSingleton<IJobHandler, RepairCycleHandler>();
        services.AddSingleton<RepairRecheckService>();
        services.AddSingleton<LineageRecheckExecutor>();
        services.AddSingleton(provider => new Lazy<RepairRecheckService>(provider.GetRequiredService<RepairRecheckService>));
        services.AddSingleton<IssueDispositionService>();
        services.AddSingleton<RepairRecoveryReadService>();
        services.AddSingleton<IAlternateRepairPreparer, AlternateRepairPreparer>();
        services.AddSingleton(provider => new Lazy<LeadReviewService>(provider.GetRequiredService<LeadReviewService>));
        services.AddSingleton<RepairRecoveryService>();
        services.AddSingleton<WorkPlanService>();
        services.AddSingleton<IJobHandler, RepairRecheckHandler>();
        services.AddSingleton<WebTestService>();
        services.AddSingleton<IJobHandler, WebTestListHandler>();
        services.AddSingleton<IJobHandler, WebTestRunHandler>();
        services.AddSingleton<RepositoryRunService>();
        services.AddSingleton<Atlas.IGuideRunResults, RepositoryGuideResults>();
        services.AddSingleton<RepositoryCleanUp>();
        services.AddSingleton<IJobHandler, RepositoryRunHandler>();
        services.AddSingleton<IJobHandler, RepositoryCleanUpHandler>();
        services.AddSingleton<IssueVerificationService>();
        services.AddSingleton<BehavioralReviewService>();
        services.AddSingleton<BehavioralCoveragePreviewService>();
        services.AddSingleton<BehavioralReviewHandler>();
        services.AddSingleton<IJobHandler>(provider => provider.GetRequiredService<BehavioralReviewHandler>());
        services.AddSingleton<BehavioralAdvisoryService>();
        services.AddSingleton<IJobHandler, BehavioralAdvisoryHandler>();
        services.AddSingleton<IJobHandler, IssueVerificationHandler>();
        return services;
    }
}
