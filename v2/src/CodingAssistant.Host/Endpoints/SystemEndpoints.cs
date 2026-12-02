using CodingAssistant.Host.Security;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Health, status and the Windows browser-session bootstrap.</summary>
public static class SystemEndpoints
{
    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder app, RouteGroupBuilder api)
    {
        // Outside /api: unauthenticated liveness only, no data.
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

        api.MapGet("/status", () => Results.Ok(new
        {
            product = "CodingAssistant",
            generation = "v2",
            localOnly = true,
            executionEnabled = false,
        }));

        api.MapPost("/local-session", (HttpContext context, BrowserSessions sessions) =>
        {
            if (!OperatingSystem.IsWindows())
            {
                return Results.NotFound();
            }

            return BrowserSessions.MayBootstrap(context.Request)
                ? Results.Ok(new
                {
                    sessionToken = sessions.Issue(),
                    lifetimeSeconds = (int)BrowserSessions.Lifetime.TotalSeconds,
                })
                : Results.StatusCode(StatusCodes.Status403Forbidden);
        });

        return app;
    }
}
