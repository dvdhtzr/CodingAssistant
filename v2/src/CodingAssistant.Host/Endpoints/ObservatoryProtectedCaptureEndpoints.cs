using System.Net;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Security;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryProtectedCaptureEndpoints
{
    internal static bool MayRead(HttpContext http)
    {
        var request = http.Request;
        return OperatingSystem.IsWindows() && request.Scheme == "http" && request.Host.Host == "127.0.0.1" &&
            (http.Connection.RemoteIpAddress is null || IPAddress.IsLoopback(http.Connection.RemoteIpAddress)) &&
            (!request.Headers.ContainsKey("Origin") || request.Headers.Origin == $"http://{request.Host}") &&
            (!request.Headers.ContainsKey("Sec-Fetch-Site") || request.Headers["Sec-Fetch-Site"] == "same-origin") &&
            SecurityMiddleware.IsAuthenticated(http);
    }

    public static void MapObservatoryProtectedCaptures(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/observatory/invocations/{invocationId}/captures",
            async (string projectId, string invocationId, long? revision, HttpContext http, IProtectedCaptureReader reader) =>
            {
                await DeliverAsync<ProtectedCaptureList>(http, projectId, invocationId, null, revision,
                    (deliver, cancellation) => reader.ListAsync(ProjectId.Parse(projectId), invocationId, revision!.Value,
                        deliver, cancellation), list => list.Captures.Count);
            });

        api.MapGet("/projects/{projectId}/observatory/invocations/{invocationId}/captures/{captureId}",
            async (string projectId, string invocationId, string captureId, long? revision, HttpContext http, IProtectedCaptureReader reader) =>
            {
                await DeliverAsync<ProtectedCaptureDetail>(http, projectId, invocationId, captureId, revision,
                    (deliver, cancellation) => reader.ReadAsync(ProjectId.Parse(projectId), invocationId, captureId, revision!.Value,
                        deliver, cancellation), _ => 1);
            });
    }

    private static async Task DeliverAsync<T>(HttpContext http, string projectId, string invocationId, string? captureId,
        long? revision, Func<Func<T, CancellationToken, Task<bool>>, CancellationToken, Task<bool>> read, Func<T, int> count)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!MayRead(http) || !HexId.IsValid(projectId) || !HexId.IsValid(invocationId) ||
            (captureId is not null && !HexId.IsValid(captureId)) || revision is null or <= 0)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            if (await read(async (value, cancellation) =>
            {
                // Revalidate the bearer (including session expiry) at delivery, inside
                // the store's consent serialization boundary. No exception/body logging.
                if (!MayRead(http) || cancellation.IsCancellationRequested)
                {
                    return false;
                }

                var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("CodingAssistant.Observatory.ReadAudit");
                logger.LogInformation("Protected capture delivery admitted: project {ProjectId}, invocation {InvocationId}, capture {CaptureId}, revision {Revision}, count {Count}",
                    projectId, invocationId, captureId, revision, count(value));
                var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
                if (!MayRead(http) || cancellation.IsCancellationRequested ||
                    (value is ProtectedCaptureDetail detail && detail.Capture.ExpiresUtc <= now) ||
                    (value is ProtectedCaptureList list && list.Captures.Any(capture => capture.ExpiresUtc <= now)))
                {
                    return false;
                }

                await http.Response.WriteAsJsonAsync(value, cancellationToken: cancellation);
                return true;
            }, budget.Token))
            {
                return;
            }
        }
        catch (Exception)
        {
            // Key, authentication tag, malformed data, cancellation and storage errors
            // are indistinguishable to the caller; do not log potentially sensitive exceptions.
            if (http.Response.HasStarted)
            {
                http.Abort();
                return;
            }
        }

        http.Response.StatusCode = StatusCodes.Status404NotFound;
    }
}
