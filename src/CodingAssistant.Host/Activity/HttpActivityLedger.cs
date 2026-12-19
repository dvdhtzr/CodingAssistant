using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CodingAssistant.Host.Activity;

public sealed record HttpActivity(long Sequence, DateTimeOffset RecordedUtc, string Method, string Route, int StatusCode,
    int DurationMs);

public sealed record HttpActivityPage(IReadOnlyList<HttpActivity> Events, long LastSequence, bool Truncated, int Capacity);

/// <summary>
/// Bounded, in-memory metadata about recent authenticated API requests, for the live studio view
/// (ported from v1 <c>LocalHttpActivityLedger</c>). Not an audit log. It records only the method,
/// the server-defined route template, the status and the duration: never the request URL, query
/// string, route values, headers, body or tokens.
/// </summary>
public sealed partial class HttpActivityLedger(TimeProvider clock)
{
    public const int Capacity = 120;
    public const int MaxPage = 40;

    private readonly Lock _gate = new();
    private readonly Queue<HttpActivity> _recent = new();
    private long _lastSequence;

    public void Record(string method, string? routeTemplate, int status, TimeSpan elapsed)
    {
        // Only a server-defined template is accepted, so request values can never leak in.
        var route = routeTemplate is not null && SafeTemplate().IsMatch(routeTemplate) ? routeTemplate : "API request";
        var safeMethod = method is "GET" or "POST" or "PUT" or "DELETE" or "PATCH" ? method : "OTHER";
        var safeStatus = status is >= 100 and <= 599 ? status : 500;
        var ms = (int)Math.Clamp(Math.Round(elapsed.TotalMilliseconds), 0, 600_000);
        lock (_gate)
        {
            _recent.Enqueue(new HttpActivity(++_lastSequence, clock.GetUtcNow(), safeMethod, route, safeStatus, ms));
            if (_recent.Count > Capacity)
            {
                _recent.Dequeue();
            }
        }
    }

    public HttpActivityPage Read(long after, int limit)
    {
        var from = Math.Max(0, after);
        var take = Math.Clamp(limit, 1, MaxPage);
        lock (_gate)
        {
            var oldest = _recent.Count > 0 ? _recent.Peek().Sequence : _lastSequence + 1;
            var truncated = from > 0 && from < oldest - 1;
            var items = _recent.Where(e => e.Sequence > from).ToArray();
            if (items.Length > take)
            {
                truncated |= from > 0;
                items = items[^take..];
            }

            return new HttpActivityPage(items, _lastSequence, truncated, Capacity);
        }
    }

    [GeneratedRegex("^[a-zA-Z0-9_./{}:?-]{1,160}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeTemplate();
}

public static class HttpActivityMiddleware
{
    public const string ReadPath = "/api/http-activity";

    /// <summary>
    /// Records authenticated API requests. Must run after the security middleware, so rejected
    /// requests never reach it. Reading the feed, the hub and the bootstrap are not recorded,
    /// so watching the feed does not create activity of its own.
    /// </summary>
    public static IApplicationBuilder UseHttpActivityLedger(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            if (!path.StartsWithSegments("/api") || path.StartsWithSegments(ReadPath) ||
                path.StartsWithSegments(ActivityHub.Path) || path.StartsWithSegments(Security.SecurityMiddleware.BootstrapPath))
            {
                await next(context);
                return;
            }

            var started = Stopwatch.GetTimestamp();
            try
            {
                await next(context);
            }
            finally
            {
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
                context.RequestServices.GetRequiredService<HttpActivityLedger>()
                    .Record(context.Request.Method, route, context.Response.StatusCode, Stopwatch.GetElapsedTime(started));
            }
        });
}
