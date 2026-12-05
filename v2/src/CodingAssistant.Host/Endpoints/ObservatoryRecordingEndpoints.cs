using CodingAssistant.Application.Observatory;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryRecordingEndpoints
{
    public static void MapObservatoryRecording(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/observatory/recording", async (string projectId,
            ProjectService projects, HttpContext http, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            _ = await projects.GetAsync(project, cancellation);
            var policy = RecordingPolicy.Default(project);
            http.Response.Headers.CacheControl = "no-store";
            // A reader is registered only by qualified production composition or isolated tests.
            var reader = http.RequestServices.GetService<IProtectedCaptureReader>();
            if (reader is not null && ObservatoryProtectedCaptureEndpoints.MayRead(http))
            {
                policy = await reader.ReadPolicyAsync(project, cancellation);
                return Results.Ok(QualifiedStatus(http, policy));
            }

            return Results.Ok(new
            {
                projectId = project.Value,
                revision = policy.Revision,
                level = policy.Level.ToString(),
                protectedCaptureQualified = false,
                protectedCaptureAvailable = false,
                reason = "SecurityQualificationPending",
            });
        });
    }

    internal static object QualifiedStatus(HttpContext http, RecordingPolicy policy)
    {
        var keyStatus = http.RequestServices.GetService<IObservatoryKeyStatus>();
        var control = http.RequestServices.GetService<IRecordingPolicyControl>() is not null;
        var inventory = http.RequestServices.GetService<IObservatoryDiagnosticAccess>() is not null;
        var purge = control && http.RequestServices.GetService<IObservatoryRetention>() is not null;
        if (keyStatus is null)
        {
            return new
            {
                projectId = policy.ProjectId.Value,
                revision = policy.Revision,
                level = policy.Level.ToString(),
                protectedCaptureQualified = true,
                protectedCaptureAvailable = policy.Level != RecordingLevel.Operational,
                diagnosticAccessAvailable = inventory,
                policyControlAvailable = control,
                purgeAvailable = purge,
                reason = policy.Level == RecordingLevel.Operational ? "NoCurrentConsent" : "QualificationOnly",
            };
        }

        var ready = keyStatus.IsAvailable();
        return new
        {
            projectId = policy.ProjectId.Value,
            revision = policy.Revision,
            level = policy.Level.ToString(),
            protectedCaptureQualified = true,
            protectedCaptureAvailable = ready && policy.Level != RecordingLevel.Operational,
            diagnosticAccessAvailable = inventory,
            policyControlAvailable = control,
            purgeAvailable = purge,
            protectedKeyReady = ready,
            reason = policy.Level == RecordingLevel.Operational ? "NoCurrentConsent" :
                ready ? "CurrentConsent" : "KeyUnavailable",
        };
    }
}
