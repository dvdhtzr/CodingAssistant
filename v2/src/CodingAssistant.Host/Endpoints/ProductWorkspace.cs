using System.Text.RegularExpressions;
using CodingAssistant.Host.Configuration;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Only the fixed compiled V9 shell and hashed JS/CSS assets. Data stays behind /api.
/// The standalone Observatory has its own unchanged opt-in route and bundle.</summary>
internal static partial class ProductWorkspace
{
    public static void MapProductWorkspace(this WebApplication app, CodingAssistantOptions options)
    {
        var root = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "product");
        app.MapGet("/", () =>
        {
            var index = Path.Combine(root, "product.html");
            if (File.Exists(index))
            {
                return Results.File(index, "text/html; charset=utf-8");
            }

            var link = options.ObservatoryEnabled
                ? "<p><a href=\"/observatory\" target=\"_blank\" rel=\"noopener noreferrer\">Open Agent Observatory</a></p>"
                : "";
            return Results.Content("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>CodingAssistant v2</title>" +
                "<h1>CodingAssistant v2</h1><p>Product frontend not built. See the V2 Web README.</p>" + link + "</html>",
                "text/html; charset=utf-8", statusCode: StatusCodes.Status503ServiceUnavailable);
        }).ExcludeFromDescription();

        app.MapGet("/product/assets/{name}", (string name) =>
        {
            if (!AssetName().IsMatch(name))
            {
                return Results.NotFound();
            }

            var path = Path.Combine(root, "assets", name);
            return File.Exists(path)
                ? Results.File(path, name.EndsWith(".css", StringComparison.Ordinal) ? "text/css; charset=utf-8" : "text/javascript; charset=utf-8")
                : Results.NotFound();
        }).ExcludeFromDescription();
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\.(?:js|css)\z", RegexOptions.CultureInvariant)]
    private static partial Regex AssetName();
}
