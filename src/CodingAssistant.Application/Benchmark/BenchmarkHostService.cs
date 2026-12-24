using System.Runtime.InteropServices;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;

namespace CodingAssistant.Application.Benchmark;

/// <summary>
/// Reads this host for a preflight, from what the application can already see: its own runtime, its own
/// view of the machine's cores and memory, the local Ollama server's version over the loopback address
/// the catalog already uses, and the installed digest of one model from that same catalog.
///
/// It starts no program, opens no new address and installs nothing. What it cannot see that way — the
/// Node version, the processor's name on platforms that do not expose one, whether a GPU is present —
/// it takes from what the owner stated, and when that is absent too it reports the value as unread
/// rather than filling it in. An unread value is what makes a preflight block.
/// </summary>
/// <remarks>
/// The local server's version reader is registered with the initial-engineering protocol authority, so
/// a composition that does not include it has no reader at all. That is not an error here: an absent
/// reader reads nothing, and a version nothing read is unread, which is the answer this service already
/// gives for every value it cannot see.
/// </remarks>
public sealed class BenchmarkHostService(IModelCatalog catalog, ILocalOllamaVersion? ollama = null)
{
    private readonly IModelCatalog catalog = catalog;
    private readonly ILocalOllamaVersion? ollama = ollama;

    /// <summary>
    /// One reading, for the model the cohort pinned by name. A digest the catalog cannot observe
    /// unambiguously comes back unread, which is the same answer it gives the rest of the application.
    /// </summary>
    public async Task<BenchmarkHostReadback> ReadAsync(string model, BenchmarkHostStatement stated,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(stated);
        var dotnet = BenchmarkPreflightComposer.DotnetVersion(RuntimeInformation.FrameworkDescription);
        var version = ollama is null ? null : Version(await ollama.ReadAsync(cancellation));
        var digest = await catalog.DigestAsync(model ?? "", cancellation);
        var (cores, megabytes) = BenchmarkPreflightComposer.Capacity();
        var cpu = BenchmarkPreflightComposer.ProcessorName(Environment.GetEnvironmentVariable)
            ?? Stated(stated.Cpu);
        var node = Stated(stated.NodeVersion);

        var unread = new List<string>();
        Unless(dotnet, BenchmarkPreflightComposer.Dotnet);
        Unless(node, BenchmarkPreflightComposer.Node);
        Unless(version, BenchmarkPreflightComposer.Ollama);
        Unless(cpu, BenchmarkPreflightComposer.Cpu);
        Unless(digest, BenchmarkPreflightComposer.Model);

        return new BenchmarkHostReadback(dotnet, node, version, cpu, cores, megabytes,
            stated.GpuPresent ?? false, digest, unread);

        void Unless(string? value, string name)
        {
            if (value is not { Length: > 0 })
            {
                unread.Add(name);
            }
        }
    }

    /// <summary>A version the owner typed, bounded and trimmed, or nothing.</summary>
    private static string? Stated(string? value)
    {
        var trimmed = (value ?? "").Trim();
        return trimmed.Length is > 0 and <= Domain.Benchmark.BenchmarkHost.MaximumVersion ? trimmed : null;
    }

    /// <summary>The local server's version as it reported it, bounded; nothing when it did not answer.</summary>
    private static string? Version(string? reported) => Stated(reported);
}
