using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Errors;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryPolicyControlEndpoints
{
    // The custom header forces a preflight on other origins; CORS is not enabled.
    internal static bool MayChange(HttpContext http) =>
        ObservatoryProtectedCaptureEndpoints.MayRead(http) &&
        http.Request.Headers["X-CodingAssistant-Client"] == "observatory-recording" &&
        http.Request.Headers["Sec-Fetch-Site"] == "same-origin" &&
        http.Request.Headers.Origin == $"http://{http.Request.Host}";

    public static void MapObservatoryPolicyControl(this RouteGroupBuilder api)
    {
        api.MapPut("/projects/{projectId}/observatory/recording", async (string projectId,
            HttpContext http, IRecordingPolicyControl control) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!MayChange(http) || !HexId.IsValid(projectId))
            {
                return Results.NotFound();
            }

            using var budget = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                // Strict bounded input, no model-bound request DTO or exception details in logs.
                if (!http.Request.HasJsonContentType() || http.Request.ContentLength is > 1024)
                {
                    return Results.BadRequest();
                }

                var buffer = new byte[1025];
                try
                {
                    var length = 0;
                    while (length < buffer.Length)
                    {
                        var read = await http.Request.Body.ReadAsync(buffer.AsMemory(length), budget.Token);
                        if (read == 0)
                        {
                            break;
                        }

                        length += read;
                    }

                    if (length is < 1 or > 1024)
                    {
                        return Results.BadRequest();
                    }

                    using var document = JsonDocument.Parse(buffer.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 4 });
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3 ||
                        root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != 3 ||
                        !root.TryGetProperty("expectedRevision", out var revision) || revision.ValueKind != JsonValueKind.Number ||
                        !revision.TryGetInt64(out var expected) || expected < 0 ||
                        !root.TryGetProperty("level", out var levelField) || levelField.ValueKind != JsonValueKind.String ||
                        !root.TryGetProperty("confirmation", out var confirmation) || confirmation.ValueKind != JsonValueKind.String)
                    {
                        return Results.BadRequest();
                    }

                    var level = levelField.GetString() switch
                    {
                        "Operational" => RecordingLevel.Operational,
                        "Detailed" => RecordingLevel.Detailed,
                        "FullProtocol" => RecordingLevel.FullProtocol,
                        _ => (RecordingLevel?)null,
                    };
                    var phrase = confirmation.GetString();
                    if (level is null || phrase is null || phrase.Length > 100)
                    {
                        return Results.BadRequest();
                    }

                    var policy = await control.ChangeAsync(ProjectId.Parse(projectId), expected, level.Value, phrase,
                        () => MayChange(http) && !budget.IsCancellationRequested, budget.Token);
                    return Results.Ok(new
                    {
                        projectId = policy.ProjectId.Value,
                        revision = policy.Revision,
                        level = policy.Level.ToString(),
                        protectedCaptureQualified = true,
                        protectedCaptureAvailable = policy.Level != RecordingLevel.Operational,
                        diagnosticAccessAvailable = http.RequestServices.GetService<IObservatoryDiagnosticAccess>() is not null,
                        policyControlAvailable = true,
                        purgeAvailable = http.RequestServices.GetService<IObservatoryRetention>() is not null,
                        reason = policy.Level == RecordingLevel.Operational ? "NoCurrentConsent" : "QualificationOnly",
                    });
                }
                finally
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer);
                }
            }
            catch (DomainException error)
            {
                return ErrorResults.For(error.Error);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
            catch (Exception)
            {
                // Includes key/storage/cancellation failure; do not log raw exceptions.
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
    }
}
