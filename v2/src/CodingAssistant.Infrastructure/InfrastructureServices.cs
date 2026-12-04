using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Delegation;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Review;
using CodingAssistant.Application.Skills;
using CodingAssistant.Infrastructure.GitHub;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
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
        services.AddDbContextFactory<AppDbContext>(options => Configure(options, database));
        services.AddSingleton<IJobStore, EfJobStore>();
        services.AddSingleton<IProjectStore, EfProjectStore>();
        services.AddSingleton<EfActivityStore>();
        services.AddSingleton<IActivityReader>(provider => provider.GetRequiredService<EfActivityStore>());
        services.AddSingleton<IObservatoryHistoryReader>(provider => provider.GetRequiredService<EfActivityStore>());
        services.AddSingleton<IActivityWriter>(provider => provider.GetRequiredService<EfActivityStore>());
        services.AddSingleton<IRoleModelStore, EfRoleModelStore>();
        services.AddSingleton<IInferenceLeaseStore, EfInferenceLeaseStore>();
        services.AddSingleton<IModelCatalog>(new OllamaModelCatalog());
        services.AddSingleton<IInterviewStore, EfInterviewStore>();
        services.AddSingleton<ISkillStore, EfSkillStore>();
        services.AddSingleton<IPlanningStore, EfPlanningStore>();
        services.AddSingleton<IDelegationStore, EfDelegationStore>();
        services.AddSingleton<IEngineeringStore, EfEngineeringStore>();
        services.AddSingleton<ILeadReviewStore, EfLeadReviewStore>();
        services.AddSingleton<IRepairProposalStore, EfRepairProposalStore>();
        services.AddSingleton<IRepairCycleStore, EfRepairCycleStore>();
        services.AddSingleton<IRepairRecheckStore, EfRepairRecheckStore>();
        services.AddSingleton<IRepairRecoveryStore, EfRepairRecoveryStore>();
        services.AddSingleton<IIssueDispositionStore, EfIssueDispositionStore>();
        services.AddSingleton<IWorkPlanStore, EfWorkPlanStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IEngineeringVerificationReader, EfEngineeringVerificationReader>();
        services.AddSingleton<IObservatorySourceWriteReader, EfObservatorySourceWriteReader>();
        services.AddSingleton<IAtlasImportStore, EfAtlasImportStore>();
        services.AddSingleton<IDraftStore, EfDraftStore>();
        services.AddSingleton<ITaskBuildStore, EfTaskBuildStore>();
        services.AddSingleton<IM1IntentStore, EfM1IntentStore>();
        services.AddSingleton<ISourceSmokeEvidenceStore, EfSourceSmokeEvidenceStore>();
        services.AddSingleton<IDeliveryEvidenceReader, EfDeliveryEvidenceReader>();
        services.AddSingleton<IHtmlArtifactStore, EfHtmlArtifactStore>();
        services.TryAddSingleton<IGitHubArchiveDownloader>(_ => new GitHubArchiveDownloader());
        return services;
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
