using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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

        services.AddSingleton<InferenceScheduler>();
        services.AddSingleton<InferenceGate>();
        services.AddSingleton<RoleModelService>();

        // Replaced by Discovery (slice V2) with the interview's and specification's models.
        services.TryAddSingleton<IInheritedModelSource, NoInheritedModel>();
        return services;
    }
}
