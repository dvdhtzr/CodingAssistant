using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Capabilities;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Delegation;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Review;
using CodingAssistant.Application.Skills;
using CodingAssistant.Infrastructure.Capabilities;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Execution.Repositories;
using CodingAssistant.Infrastructure.GitHub;
using CodingAssistant.Infrastructure.Knowledge;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodingAssistant.Infrastructure;

public static class InfrastructureServices
{
    /// <summary>Registers the v2 database and the repositories that own its tables.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string dataDirectory)
    {
        var database = new SqliteDatabase(dataDirectory);
        services.AddSingleton(database);
        services.AddSingleton(_ => new DataDirectoryLease(dataDirectory));
        services.AddDbContextFactory<AppDbContext>(options => Configure(options, database));
        services.AddSingleton<IJobStore, EfJobStore>();
        services.AddSingleton<ICoordinationPlanningLifecycleStore, EfCoordinationPlanningLifecycleStore>();
        services.AddSingleton<ICoordinationSourceLifecycleStore, EfCoordinationPlanningLifecycleStore>();
        services.AddSingleton<IJobCancellationFence, EfCoordinationPlanningLifecycleStore>();
        services.AddSingleton<ICoordinationPlanningExecutionStore, EfCoordinationPlanningExecutionStore>();
        services.AddSingleton<ICoordinationSourceExecutionStore, EfCoordinationSourceExecutionStore>();
        services.AddSingleton<ICoordinationLeadAdmissionStore, EfLeadReviewStore>();
        services.AddSingleton<IProjectStore, EfProjectStore>();
        services.AddSingleton<EfActivityStore>();
        services.AddSingleton<IActivityReader>(provider => provider.GetRequiredService<EfActivityStore>());
        services.AddSingleton<IObservatoryHistoryReader>(provider => provider.GetRequiredService<EfActivityStore>());
        services.AddSingleton<IObservatoryRoleHistoryReader>(provider => provider.GetRequiredService<EfActivityStore>());
        services.AddSingleton<IActivityWriter>(provider => provider.GetRequiredService<EfActivityStore>());
        services.AddSingleton<IRoleModelStore, EfRoleModelStore>();
        services.AddSingleton<IMcpFixtureGrantStore, EfMcpFixtureGrantStore>();
        services.AddSingleton<IKnowledgeSourceStore, EfKnowledgeSourceStore>();
        services.AddSingleton<IKnowledgeEvaluationStore, EfKnowledgeEvaluationStore>();
        services.AddSingleton<IKnowledgeEvaluationPairPlanStore, EfKnowledgeEvaluationPairPlanStore>();
        services.AddSingleton<IKnowledgeIndexStore, EfKnowledgeIndexStore>();
        services.AddSingleton<IDocumentationStagingStore, EfDocumentationStagingStore>();
        services.AddSingleton<EfKnowledgeRetrievalStore>();
        services.AddSingleton<IKnowledgeRetrievalStore>(provider => provider.GetRequiredService<EfKnowledgeRetrievalStore>());
        services.AddSingleton<IRoleKnowledgeRetrievalStore>(provider => provider.GetRequiredService<EfKnowledgeRetrievalStore>());
        services.AddSingleton<IInferenceLeaseStore, EfInferenceLeaseStore>();
        services.AddSingleton<IModelCatalog>(new OllamaModelCatalog());
        services.AddSingleton<IInterviewStore, EfInterviewStore>();
        services.AddSingleton<ISkillStore, EfSkillStore>();
        services.AddSingleton<IPlanningStore, EfPlanningStore>();
        services.AddSingleton<IDelegationStore, EfDelegationStore>();
        services.AddSingleton<ICollaborationStore, EfCollaborationStore>();
        services.AddSingleton<ICollaborationDecisionStore, EfCollaborationDecisionStore>();
        services.AddSingleton<IDelegatedReviewStore, EfDelegatedReviewStore>();
        services.AddSingleton<IDelegatedRepairGrantStore, EfDelegatedRepairGrantStore>();
        services.AddSingleton<ILineageRepairStore, EfLineageRepairStore>();
        services.AddSingleton<ILineageChildReviewStore, EfLineageChildReviewStore>();
        services.AddSingleton<ILineageChildInvestigationStore, EfLineageChildInvestigationStore>();
        services.AddSingleton<ILineageContinuationStore, EfLineageContinuationStore>();
        services.AddSingleton<IDelegatedTriageStore, EfDelegatedTriageStore>();
        services.AddSingleton<IAgentCommunicationStore, EfAgentCommunicationStore>();
        services.AddSingleton<IEngineeringStore, EfEngineeringStore>();
        services.AddSingleton<ICoordinationSourceAdmissionStore, EfEngineeringStore>();
        services.AddSingleton<IEngineeringKnowledgeStore, EfEngineeringStore>();
        services.AddSingleton<ILeadReviewStore, EfLeadReviewStore>();
        services.AddSingleton<IReviewKnowledgeStore, EfLeadReviewStore>();
        services.AddSingleton<IRepairProposalStore, EfRepairProposalStore>();
        services.AddSingleton<ICoordinationRepairPreparationStore, EfRepairProposalStore>();
        services.AddSingleton<IRepairCycleStore, EfRepairCycleStore>();
        services.AddSingleton<IRepairRecheckStore, EfRepairRecheckStore>();
        services.AddSingleton<IRepairRecoveryStore, EfRepairRecoveryStore>();
        services.AddSingleton<IIssueDispositionStore, EfIssueDispositionStore>();
        services.AddSingleton<IWorkPlanStore, EfWorkPlanStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IEngineeringVerificationReader, EfEngineeringVerificationReader>();
        services.AddSingleton<IObservatorySourceWriteReader, EfObservatorySourceWriteReader>();
        services.AddSingleton<IObservatoryLineageReader, EfObservatoryLineageReader>();
        services.AddSingleton<IObservatoryArtifactReader, EfObservatoryArtifactReader>();
        services.AddSingleton<IAtlasImportStore, EfAtlasImportStore>();
        services.AddSingleton<IProjectGuideStore, EfProjectGuideStore>();
        services.AddSingleton<Application.Changes.IProjectChangeStore, EfProjectChangeStore>();
        services.AddSingleton<Application.Reviews.IProjectReviewStore, EfProjectReviewStore>();
        services.AddSingleton<IDraftStore, EfDraftStore>();
        services.AddSingleton<ITaskBuildStore, EfTaskBuildStore>();
        services.AddSingleton<IM1IntentStore, EfM1IntentStore>();
        services.AddSingleton<ISourceSmokeEvidenceStore, EfSourceSmokeEvidenceStore>();
        services.AddSingleton<EfWebTestStore>();
        services.AddSingleton<IWebTestStore>(provider => provider.GetRequiredService<EfWebTestStore>());
        services.AddSingleton<IWebTestResults>(provider => provider.GetRequiredService<EfWebTestStore>());
        services.TryAddSingleton(WebTestRunnerOptions.Default);
        services.AddSingleton<DockerWebTestRunner>();
        services.AddSingleton<IWebTestRunner>(provider => provider.GetRequiredService<DockerWebTestRunner>());
        services.AddSingleton<IRepositoryRunStore, EfRepositoryRunStore>();
        services.AddSingleton<IRepositoryArchiveReader, RepositoryArchiveReader>();
        services.TryAddSingleton<IRepositoryRunner>(provider => new DockerRepositoryRunner(
            provider.GetRequiredService<DockerWebTestRunner>().VerifiedDocker, exe => new DockerCommand(exe)));
        services.AddSingleton<IDeliveryEvidenceReader, EfDeliveryEvidenceReader>();
        services.AddSingleton<IRunReviewEvidenceReader, EfRunReviewEvidenceReader>();
        services.AddSingleton<IIssueVerificationStore, EfIssueVerificationStore>();
        services.AddSingleton<EfBehavioralReviewStore>();
        services.AddSingleton<IBehavioralReviewStore>(provider => provider.GetRequiredService<EfBehavioralReviewStore>());
        services.AddSingleton<IBehavioralAdvisoryStore>(provider => provider.GetRequiredService<EfBehavioralReviewStore>());
        services.AddSingleton<IBehavioralMappingStore, EfBehavioralMappingStore>();
        services.AddSingleton<ITeamAuthorizationEvidenceReader, EfTeamAuthorizationEvidenceReader>();
        services.AddSingleton<IAdaptiveWorkPlanEvidenceReader, EfAdaptiveWorkPlanEvidenceReader>();
        services.AddSingleton<IHtmlArtifactStore, EfHtmlArtifactStore>();
        services.TryAddSingleton<IGitHubArchiveDownloader>(_ => new GitHubArchiveDownloader());
        services.TryAddSingleton<IGitHubNewestCommit>(_ => new GitHubNewestCommit());
        return services;
    }

    /// <summary>
    /// Registers the one reader of documentation addresses. It refuses every call unless the owner has
    /// enabled fetching, so registering it does not turn anything on.
    /// </summary>
    public static IServiceCollection AddDocumentationFetcher(this IServiceCollection services, bool enabled)
    {
        services.TryAddSingleton<IDocumentationFetcher>(provider =>
            new DocumentationFetcher(enabled, provider.GetRequiredService<TimeProvider>()));
        return services;
    }

    /// <summary>Registers the closed qualification-only MCP transport, never a generic tool dispatcher.</summary>
    public static IServiceCollection AddMcpFixtureTransport(this IServiceCollection services)
    {
        services.AddSingleton<IMcpFixtureTransport>(_ => new McpFixtureClient());
        return services;
    }

    /// <summary>
    /// Explicit qualification-only registration for the model-free M1 lifecycle seam. The
    /// default host composition never calls this method, so production remains fail-closed.
    /// </summary>
    public static IServiceCollection AddM1QualificationLifecycleForQualification(this IServiceCollection services)
    {
        services.AddSingleton<IM1QualificationJournal, SqliteM1QualificationJournal>();
        services.AddSingleton<M1QualificationLifecycle>();
        return services;
    }

    /// <summary>Registers initial-engineering protocol authority only; no model qualification or activation.</summary>
    public static IServiceCollection AddInitialEngineerProtocolPersistence(this IServiceCollection services)
    {
        services.AddSingleton<INativeEngineerAuthority, EfNativeEngineerAuthority>();
        services.AddSingleton<IQualifiedEngineerCommit>(provider =>
            (IQualifiedEngineerCommit)provider.GetRequiredService<IEngineeringStore>());
        services.TryAddSingleton<ILocalOllamaVersion, OllamaModelCatalog>();
        return services;
    }

    /// <summary>Qualified Windows composition; the Host must independently gate availability.
    /// No key generation or consent mutation during registration or startup.</summary>
    public static IServiceCollection AddProtectedObservatory(this IServiceCollection services, Func<IReadOnlyList<string>> knownSecrets)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Protected Observatory recording requires Windows.");
        }

        services.AddSingleton(provider => new WindowsObservatoryKeyStore(
            provider.GetRequiredService<SqliteDatabase>().Directory, requireInitializationReceipt: true));
        services.AddSingleton<IObservatoryKeyStatus>(provider => provider.GetRequiredService<WindowsObservatoryKeyStore>());
        services.AddSingleton(provider => new EfObservatoryCaptureStore(provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<CaptureAssociation>();
        services.AddSingleton<IProtectedRoundCapture>(provider => new EfProtectedRoundCapture(
            provider.GetRequiredService<IDbContextFactory<AppDbContext>>(), provider.GetRequiredService<EfObservatoryCaptureStore>(),
            provider.GetRequiredService<CaptureAssociation>(), provider.GetRequiredService<WindowsObservatoryKeyStore>(),
            provider.GetRequiredService<TimeProvider>(), knownSecrets));
        services.AddSingleton(provider => new EfProtectedCaptureReader(
            provider.GetRequiredService<IDbContextFactory<AppDbContext>>(), provider.GetRequiredService<EfObservatoryCaptureStore>(),
            provider.GetRequiredService<WindowsObservatoryKeyStore>(), provider.GetRequiredService<TimeProvider>(), knownSecrets));
        services.AddSingleton<IProtectedCaptureReader>(provider => provider.GetRequiredService<EfProtectedCaptureReader>());
        services.AddSingleton<IObservatoryDiagnosticAccess>(provider => provider.GetRequiredService<EfProtectedCaptureReader>());
        services.AddSingleton<IRecordingPolicyControl, EfRecordingPolicyControl>();
        services.AddSingleton<IObservatoryRetention>(provider => new EfObservatoryRetention(
            provider.GetRequiredService<IDbContextFactory<AppDbContext>>(), provider.GetRequiredService<TimeProvider>()));
        return services;
    }

    /// <summary>Explicit offline one-time initialization for an already migrated private v2 database.
    /// Refuse ambiguous existing history, existing key, or prior initialization receipt.</summary>
    public static async Task InitializeObservatoryKeyAsync(string dataDirectory, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Protected Observatory recording requires Windows.");
        }

        var database = new SqliteDatabase(dataDirectory);
        if (!File.Exists(database.FilePath))
        {
            throw new InvalidOperationException("An existing initialized v2 database is required.");
        }

        database.EnsurePrivateStorage();
        var options = new DbContextOptionsBuilder<AppDbContext>();
        Configure(options, database);
        await using var db = new AppDbContext(options.Options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        if (await db.ObservatoryPolicies.AnyAsync(cancellation) || await db.ObservatoryCaptures.AnyAsync(cancellation) ||
            await db.ObservatoryCaptureMetadata.AnyAsync(cancellation))
        {
            throw new InvalidOperationException("Existing recording history prevents key initialization.");
        }

        cancellation.ThrowIfCancellationRequested();
        new WindowsObservatoryKeyStore(database.Directory, requireInitializationReceipt: true).InitializeOnce();
        await transaction.CommitAsync(cancellation);
    }

    internal static void Configure(DbContextOptionsBuilder options, SqliteDatabase database) =>
        options.UseSqlite(database.ConnectionString).AddInterceptors(new SqliteSafetyInterceptor(database));
}

/// <summary>Used only by <c>dotnet ef</c> to create migrations; never at run time.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options;
        return new AppDbContext(options);
    }
}
