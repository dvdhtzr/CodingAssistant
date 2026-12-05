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
            // Only isolated qualification composition can provide a reader.
            // No production configuration switch or mutation service exists.
            var reader = http.RequestServices.GetService<IProtectedCaptureReader>();
            if (reader is not null && ObservatoryProtectedCaptureEndpoints.MayRead(http))
            {
                policy = await reader.ReadPolicyAsync(project, cancellation);
                return Results.Ok(new
                {
                    projectId = project.Value,
                    revision = policy.Revision,
                    level = policy.Level.ToString(),
                    protectedCaptureQualified = true,
                    protectedCaptureAvailable = policy.Level != RecordingLevel.Operational,
                    diagnosticAccessAvailable = http.RequestServices.GetService<IObservatoryDiagnosticAccess>() is not null,
                    policyControlAvailable = http.RequestServices.GetService<IRecordingPolicyControl>() is not null,
                    purgeAvailable = http.RequestServices.GetService<IRecordingPolicyControl>() is not null &&
                        http.RequestServices.GetService<IObservatoryRetention>() is not null,
                    reason = policy.Level == RecordingLevel.Operational ? "NoCurrentConsent" : "QualificationOnly",
                });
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
}
