using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Infrastructure.Execution.Repositories;

/// <summary>
/// Starts the web parts of a project together, without any network, and lets a browser in a container of its own open each of
/// them. Nothing on this computer can reach the parts. The owner gets a picture.
/// </summary>
internal sealed class RepositoryStart(RepositoryStepContainers containers, Func<RepositoryStepKind, string, Task> onStep, CancellationToken cancellation)
{
    internal const int MaxImage = 150_000;

    /// <summary>More pictures would not fit in a saved result.</summary>
    internal const int MaxImages = 2;

    private const string Marker = "PICTURE ";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(110);

    public async Task<IReadOnlyList<RepositoryStep>> RunAsync(IReadOnlyList<RepositoryTarget> targets, IReadOnlyList<RepositoryStep> done)
    {
        var web = targets.Where(t => t.Port is not null).ToArray();
        var ready = web.Where(t => done.Where(s => s.Part == t.Name && s.Kind is RepositoryStepKind.Download or RepositoryStepKind.Build)
            .All(s => s.Status == RepositoryStepStatus.Passed)).ToArray();
        if (ready.Length == 0)
        {
            return [.. web.Select(t => Skipped(t.Name))];
        }

        // The first container only holds the shared "localhost", so a part that ends does not take it away from the others.
        var owner = await containers.KeepAsync(RepositoryContainers.NodeImage, null, false, "/tmp", [], ["sleep", "1800"]);
        var started = new Dictionary<RepositoryTarget, string>();
        foreach (var target in ready)
        {
            var file = target.Path[(target.Path.LastIndexOf('/') + 1)..];
            string[] command = target.Tool == RepositoryTool.DotNet ? ["dotnet", "run", "--project", "./" + file, "--no-build"]
                : ["npm", "run", target.Script ?? "start"];
            started[target] = await containers.KeepAsync(RepositoryContainers.ImageOf(target.Tool), owner, true,
                RepositoryStepContainers.FolderOf(target),
                [string.Create(CultureInfo.InvariantCulture, $"ASPNETCORE_URLS=http://localhost:{target.Port}")], command);
        }

        var steps = new List<RepositoryStep>();
        foreach (var target in web)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!started.TryGetValue(target, out var id))
            {
                steps.Add(Skipped(target.Name));
                continue;
            }

            await onStep(RepositoryStepKind.Start, target.Name);
            var clock = Stopwatch.StartNew();
            var seen = await containers.VisitAsync(RepositoryContainers.NodeImage, owner,
                ["node", "-e", DockerRepositoryRunner.Resource("take_picture.js"), target.Port!.Value.ToString(CultureInfo.InvariantCulture)], Limit);
            var page = Page(seen.Output);
            if (page is not null && steps.Count(s => s.Page?.Jpeg is not null) == MaxImages)
            {
                page = page with { Jpeg = null };
            }

            steps.Add(new RepositoryStep(RepositoryStepKind.Start, target.Name,
                page is null ? RepositoryStepStatus.TimedOut : page.Status < 500 ? RepositoryStepStatus.Passed : RepositoryStepStatus.Failed,
                (int)clock.Elapsed.TotalSeconds, RepositoryOutput.Shown(await containers.LogsAsync(id)), null, [], page));
        }

        return steps;
    }

    /// <summary>Reads the one line of the picture script. Anything unexpected counts as no answer, because the page is not trusted.</summary>
    internal static RepositoryPage? Page(string output)
    {
        var line = output.Split('\n').LastOrDefault(l => l.StartsWith(Marker, StringComparison.Ordinal));
        try
        {
            using var json = JsonDocument.Parse(line?[Marker.Length..] ?? "null");
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                json.RootElement.GetProperty("status") is not { ValueKind: JsonValueKind.Number } status || !status.TryGetInt32(out var code) ||
                code is < 100 or > 599)
            {
                return null;
            }

            var title = RepositoryOutput.Shown(json.RootElement.GetProperty("title").GetString() ?? "").Replace('\n', ' ');
            var image = json.RootElement.GetProperty("image");
            var jpeg = image.ValueKind == JsonValueKind.String && image.TryGetBytesFromBase64(out var bytes) && bytes.Length <= MaxImage &&
                bytes.AsSpan().StartsWith<byte>([0xFF, 0xD8, 0xFF]) ? bytes : null;
            return new RepositoryPage(code, title.Length <= 200 ? title : title[..200], jpeg);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static RepositoryStep Skipped(string part) => new(RepositoryStepKind.Start, part, RepositoryStepStatus.Skipped, 0, "", null, []);
}
