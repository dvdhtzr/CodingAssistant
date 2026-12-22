using CodingAssistant.Domain.Execution;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodingAssistant.NativePilot;

/// <summary>The only part of the pilot the application may use. Nothing here can start an execution.</summary>
public static class NativePilotServices
{
    /// <summary>Registers read-only checks of saved pilot evidence. Not a runtime adapter.</summary>
    public static IServiceCollection AddNativePilotEvidence(this IServiceCollection services)
    {
        services.TryAddSingleton<IBehavioralDriverEvidenceSource>(_ => new BehavioralDriverEvidenceSource());
        services.TryAddSingleton<INativePlanReceipts>(_ => new NativePlanReceipts());
        return services;
    }

    /// <summary>Marks pilot work left open by an earlier process as interrupted. It never replays anything.</summary>
    public static Task RecoverNativePilotAsync(this IServiceProvider services, CancellationToken cancellation) =>
        EfNativeEvaluationLedger.RecoverAsync(services.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            services.GetRequiredService<TimeProvider>(), cancellation);

    private sealed class NativePlanReceipts : INativePlanReceipts
    {
        public Task RequireAsync(AppDbContext context, NativeEvaluationReview review, NativeEvaluationIdentity current,
            CancellationToken cancellation) =>
            EfNativeEvaluationLedger.RequireSuccessorReceiptAsync(context, review, current, cancellation);
    }
}
