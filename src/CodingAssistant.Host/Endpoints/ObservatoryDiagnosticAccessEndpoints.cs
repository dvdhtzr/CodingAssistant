using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryDiagnosticAccessEndpoints
{
    public static void MapObservatoryDiagnosticAccess(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/observatory/invocations/{invocationId}/inventory",
            async (string projectId, string invocationId, long? revision, HttpContext http, IObservatoryDiagnosticAccess access) =>
            {
                await DeliverAsync<DiagnosticInventory>(http, projectId, invocationId, revision, false,
                    (deliver, cancellation) => access.InventoryAsync(ProjectId.Parse(projectId), invocationId,
                        revision!.Value, deliver, cancellation));
            });

        api.MapPost("/projects/{projectId}/observatory/invocations/{invocationId}/exports",
            async (string projectId, string invocationId, HttpContext http, IObservatoryDiagnosticAccess access) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (!ObservatoryPolicyControlEndpoints.MayChange(http) || !HexId.IsValid(projectId) || !HexId.IsValid(invocationId))
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                using var budget = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
                budget.CancelAfter(TimeSpan.FromSeconds(5));
                var buffer = new byte[1025];
                try
                {
                    if (!http.Request.HasJsonContentType() || http.Request.ContentLength is > 1024)
                    {
                        http.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }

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
                        http.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }

                    using var document = JsonDocument.Parse(buffer.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 4 });
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 4 ||
                        !root.TryGetProperty("revision", out var revisionField) || revisionField.ValueKind != JsonValueKind.Number ||
                        !revisionField.TryGetInt64(out var revision) || revision <= 0 ||
                        !root.TryGetProperty("mode", out var modeField) || modeField.ValueKind != JsonValueKind.String ||
                        !root.TryGetProperty("captureId", out var captureField) ||
                        !root.TryGetProperty("confirmation", out var confirmationField) || confirmationField.ValueKind != JsonValueKind.String)
                    {
                        http.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }

                    var confirmation = confirmationField.GetString();
                    if (confirmation is null || confirmation.Length > 160)
                    {
                        http.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }

                    if (modeField.GetString() == "Metadata" && captureField.ValueKind == JsonValueKind.Null)
                    {
                        await DeliverAsync<DiagnosticInventory>(http, projectId, invocationId, revision, true,
                            (deliver, cancellation) => access.ExportMetadataAsync(ProjectId.Parse(projectId), invocationId,
                                revision, confirmation, deliver, cancellation), budget.Token);
                    }
                    else if (modeField.GetString() == "Content" && captureField.ValueKind == JsonValueKind.String &&
                        captureField.GetString() is { } captureId && HexId.IsValid(captureId))
                    {
                        await DeliverAsync<ProtectedCaptureDetail>(http, projectId, invocationId, revision, true,
                            (deliver, cancellation) => access.ExportCaptureAsync(ProjectId.Parse(projectId), invocationId,
                                captureId, revision, confirmation, deliver, cancellation), budget.Token);
                    }
                    else
                    {
                        http.Response.StatusCode = StatusCodes.Status400BadRequest;
                    }
                }
                catch (JsonException)
                {
                    http.Response.StatusCode = StatusCodes.Status400BadRequest;
                }
                catch (Exception)
                {
                    Unavailable(http);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(buffer);
                }
            });
    }

    private static async Task DeliverAsync<T>(HttpContext http, string projectId, string invocationId, long? revision,
        bool export, Func<Func<T, CancellationToken, Task<bool>>, CancellationToken, Task<bool>> read,
        CancellationToken requestBudget = default)
    {
        http.Response.Headers.CacheControl = "no-store";
        bool Authorized() => export ? ObservatoryPolicyControlEndpoints.MayChange(http) : ObservatoryProtectedCaptureEndpoints.MayRead(http);
        if (!Authorized() || !HexId.IsValid(projectId) || !HexId.IsValid(invocationId) || revision is null or <= 0)
        {
            Unavailable(http);
            return;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, requestBudget);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            if (await read(async (value, cancellation) =>
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
                try
                {
                    var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
                    if (!Authorized() || cancellation.IsCancellationRequested || bytes.Length > 4 * 1024 * 1024 ||
                        (value is DiagnosticInventory inventory && inventory.Captures.Any(row => row.MetadataExpiresUtc <= now)) ||
                        (value is ProtectedCaptureDetail detail && detail.Capture.ExpiresUtc <= now))
                    {
                        return false;
                    }

                    http.Response.ContentType = "application/json; charset=utf-8";
                    if (export)
                    {
                        http.Response.Headers.ContentDisposition = "attachment; filename=\"observatory-diagnostics.json\"";
                    }

                    await http.Response.Body.WriteAsync(bytes, cancellation);
                    return true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(bytes);
                }
            }, budget.Token))
            {
                return;
            }
        }
        catch (Exception)
        {
            // Safe unavailable response; no raw exception, plaintext or confirmation logging.
        }

        Unavailable(http);
    }

    private static void Unavailable(HttpContext http)
    {
        if (http.Response.HasStarted)
        {
            http.Abort();
        }
        else
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
        }
    }
}
