using CodingAssistant.Host.Configuration;
using CodingAssistant.Host.Security;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Health, status and the Windows browser-session bootstrap.</summary>
public static class SystemEndpoints
{
    public sealed record StatusView(string Product, string Generation, bool LocalOnly, bool ExecutionEnabled);

    public sealed record FeatureAvailabilityView(bool KnowledgeEnabled, bool McpFixtureEnabled,
        bool ObservatoryEnabled, bool ObservatoryRoleCoverageEnabled, bool ObservatoryProtectedCaptureEnabled,
        bool DocumentationFetchEnabled);

    public sealed record LocalSessionView(string SessionToken, int LifetimeSeconds);

    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder app, RouteGroupBuilder api)
    {
        // Outside /api: unauthenticated liveness only, no data.
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

        api.MapGet("/status", () => Results.Ok(new StatusView("CodingAssistant", "v2", true, false)))
            .WithName("V9Status").Produces<StatusView>().Produces(StatusCodes.Status401Unauthorized);

        // Availability is validated Host configuration, not consent, admission, or key readiness.
        api.MapGet("/features", (CodingAssistantOptions options) => Results.Ok(new FeatureAvailabilityView(
            options.KnowledgeEnabled, options.McpFixtureEnabled, options.ObservatoryEnabled,
            options.ObservatoryRoleCoverageEnabled, options.ObservatoryProtectedCaptureEnabled,
            options.DocumentationFetchEnabled)))
            .WithName("V9Features").Produces<FeatureAvailabilityView>().Produces(StatusCodes.Status401Unauthorized);

        api.MapPost("/local-session", (HttpContext context, BrowserSessions sessions) =>
        {
            if (!OperatingSystem.IsWindows())
            {
                return Results.NotFound();
            }

            return BrowserSessions.MayBootstrap(context.Request)
                ? Results.Ok(new LocalSessionView(sessions.Issue(), (int)BrowserSessions.Lifetime.TotalSeconds))
                : Results.StatusCode(StatusCodes.Status403Forbidden);
        }).WithName("V9LocalSession").Produces<LocalSessionView>()
            .Produces(StatusCodes.Status403Forbidden).Produces(StatusCodes.Status404NotFound);

        return app;
    }
}
