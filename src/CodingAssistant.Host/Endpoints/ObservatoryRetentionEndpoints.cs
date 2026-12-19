using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Errors;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryRetentionEndpoints
{
    public static void MapObservatoryRetention(this RouteGroupBuilder api)
    {
        api.MapPost("/projects/{projectId}/observatory/recording/purge", async (string projectId,
            HttpContext http, IObservatoryRetention retention) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!ObservatoryPolicyControlEndpoints.MayChange(http) || !HexId.IsValid(projectId))
            {
                return Results.NotFound();
            }

            using var budget = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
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
                    if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                        !root.TryGetProperty("expectedRevision", out var revision) || revision.ValueKind != JsonValueKind.Number ||
                        !revision.TryGetInt64(out var expected) || expected < 0 ||
                        !root.TryGetProperty("confirmation", out var confirmation) || confirmation.ValueKind != JsonValueKind.String)
                    {
                        return Results.BadRequest();
                    }

                    var phrase = confirmation.GetString();
                    if (phrase is null || phrase.Length > 100)
                    {
                        return Results.BadRequest();
                    }

                    return Results.Ok(await retention.PurgeAsync(ProjectId.Parse(projectId), expected, phrase,
                        () => ObservatoryPolicyControlEndpoints.MayChange(http) && !budget.IsCancellationRequested, budget.Token));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(buffer);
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
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
    }
}
