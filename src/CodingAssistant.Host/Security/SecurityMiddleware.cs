namespace CodingAssistant.Host.Security;

/// <summary>
/// Security boundary for every HTTP request (ported from v1 <c>ApiHost</c>):
/// strict response headers on all responses, and bearer authentication on every
/// <c>/api</c> route except the browser-session bootstrap. A request is authenticated
/// by the owner token or by a valid browser session. Tokens never appear in URLs,
/// cookies, logs or the database.
/// </summary>
public static class SecurityMiddleware
{
    public const string BootstrapPath = "/api/local-session";

    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; " +
        "img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";

    public static IApplicationBuilder UseCodingAssistantSecurity(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers.CacheControl = "no-store";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers.XFrameOptions = "DENY";
            headers.ContentSecurityPolicy = ContentSecurityPolicy;

            if (RequiresAuthentication(context.Request) && !IsAuthenticated(context))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await next(context);
        });

    internal static bool RequiresAuthentication(HttpRequest request) =>
        request.Path.StartsWithSegments("/api") &&
        !(request.Path == BootstrapPath && HttpMethods.IsPost(request.Method));

    internal static bool IsAuthenticated(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return false;
        }

        var token = header["Bearer ".Length..];
        var services = context.RequestServices;
        return services.GetRequiredService<OwnerToken>().Matches(token) ||
            services.GetRequiredService<BrowserSessions>().IsValid(token);
    }
}
