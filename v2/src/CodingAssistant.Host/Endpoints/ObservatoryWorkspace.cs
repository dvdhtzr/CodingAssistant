using System.Text.RegularExpressions;
using CodingAssistant.Host.Configuration;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Only the compiled, read-only Observatory shell and its Vite assets. All data uses
/// the existing authenticated /api boundary; this never maps an engineering operation.</summary>
internal static partial class ObservatoryWorkspace
{
    public static void MapObservatoryWorkspace(this WebApplication app, CodingAssistantOptions options)
    {
        if (!options.ObservatoryEnabled)
        {
            return;
        }

        var root = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "observatory");
        app.MapGet("/", () => Results.Content(
            "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>CodingAssistant v2</title>" +
            "<h1>CodingAssistant v2</h1><p>Engineering Studio frontend is not yet available.</p>" +
            "<a href=\"/observatory\" target=\"_blank\" rel=\"noopener noreferrer\">Open Agent Observatory</a></html>",
            "text/html; charset=utf-8"));
        app.MapGet("/observatory", () => Serve(root, "index.html", "text/html; charset=utf-8", missingBuild: true));
        app.MapGet("/observatory/assets/{name}", (string name) =>
        {
            if (!AssetName().IsMatch(name))
            {
                return Results.NotFound();
            }

            return Serve(Path.Combine(root, "assets"), name,
                name.EndsWith(".css", StringComparison.Ordinal) ? "text/css; charset=utf-8" : "text/javascript; charset=utf-8");
        });
    }

    private static IResult Serve(string root, string name, string contentType, bool missingBuild = false)
    {
        var path = Path.Combine(root, name);
        if (File.Exists(path))
        {
            return Results.File(path, contentType);
        }

        return missingBuild
            ? Results.Text("Observatory frontend not built. See v2/src/CodingAssistant.Web/README.md.",
                statusCode: StatusCodes.Status503ServiceUnavailable)
            : Results.NotFound();
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\.(?:js|css)\z", RegexOptions.CultureInvariant)]
    private static partial Regex AssetName();
}
