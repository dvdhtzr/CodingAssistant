using System.Runtime.InteropServices;
using CodingAssistant.Domain.Benchmark;

namespace CodingAssistant.Application.Benchmark;

/// <summary>
/// What the owner states about this host because it cannot be observed from inside the application:
/// the installed Node version and whether a GPU is present. Both would need a started program or a
/// vendor tool to observe, and this application starts neither.
/// </summary>
public sealed record BenchmarkHostStatement(string? Cpu, string? NodeVersion, bool? GpuPresent);

/// <summary>
/// One reading of the host: the values that were obtained, and the names of the ones that were not.
/// Nothing here is filled in from a default — a value that could not be read is null and its name is
/// in <see cref="Unread"/>, so a preflight composed from it blocks rather than looking complete.
/// </summary>
public sealed record BenchmarkHostReadback(string? DotnetVersion, string? NodeVersion, string? OllamaVersion,
    string? Cpu, int LogicalCores, int MemoryMegabytes, bool GpuPresent, string? InstalledModelDigest,
    IReadOnlyList<string> Unread);

/// <summary>
/// Turns a reading into a preflight. It is pure: no reading, no clock and no decision about whether
/// trials may begin, which is <see cref="BenchmarkPreflight.Readiness"/>'s to make. A reading with
/// anything unread still composes, because a preflight is how an incomplete readback gets reported.
/// </summary>
public static class BenchmarkPreflightComposer
{
    /// <summary>The names this composer uses for the values a reading can be missing.</summary>
    public const string Dotnet = "dotnet version";
    public const string Node = "node version";
    public const string Ollama = "ollama version";
    public const string Cpu = "cpu";
    public const string Model = "installed model digest";

    /// <summary>
    /// The preflight this reading and these switch states describe, for this cohort and plan. The caps
    /// are taken from the cohort, so a preflight cannot record a wider cap than the cohort declared —
    /// and <see cref="BenchmarkPreflight.Readiness"/> still checks them, because a preflight may also
    /// arrive from somewhere other than here.
    /// </summary>
    public static BenchmarkPreflight Compose(string preflightId, BenchmarkEvidenceKind kind,
        BenchmarkHostReadback readback, BenchmarkCohort cohort, BenchmarkPlan plan,
        bool roundCaptureQualified, bool generatedExecutionEnabled, bool holdoutUntouched,
        DateTimeOffset readUtc)
    {
        ArgumentNullException.ThrowIfNull(readback);
        ArgumentNullException.ThrowIfNull(cohort);
        ArgumentNullException.ThrowIfNull(plan);
        var host = new BenchmarkHost(readback.DotnetVersion ?? "", readback.NodeVersion ?? "",
            readback.OllamaVersion ?? "", readback.Cpu ?? "", readback.LogicalCores,
            readback.MemoryMegabytes, readback.GpuPresent,
            readback.InstalledModelDigest ?? Domain.Primitives.Sha256Hex.Of("unread").Value);

        return new BenchmarkPreflight(preflightId, kind, host, cohort.Digest(), cohort.Revision,
            BenchmarkPreflight.Order(plan), cohort.InferenceCallCeiling, cohort.ElapsedSecondsCeiling,
            cohort.TokenCeiling, cohort.RepairAttemptCeiling, roundCaptureQualified,
            generatedExecutionEnabled, holdoutUntouched, readUtc);
    }

    /// <summary>
    /// The .NET version this application is running on, read in its own process. "10.0.100" from
    /// ".NET 10.0.100"; null if the description is not in that shape, rather than a guess at it.
    /// </summary>
    public static string? DotnetVersion(string? description)
    {
        var text = (description ?? "").Trim();
        const string prefix = ".NET ";
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var version = text[prefix.Length..].Trim();
        // A preview or build-tagged version is a version; a description with a word and a space in it,
        // such as ".NET Framework 4.8.1", is not this runtime and is refused rather than trimmed into one.
        return version.Length is > 0 and <= BenchmarkHost.MaximumVersion &&
            version.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '+')
            ? version
            : null;
    }

    /// <summary>This process's view of the host's cores and memory, in its own process.</summary>
    public static (int Cores, int Megabytes) Capacity() =>
        (Environment.ProcessorCount, (int)Math.Min(int.MaxValue,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)));

    /// <summary>The platform's own name for the processor, where it exposes one, and nothing otherwise.</summary>
    public static string? ProcessorName(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var name = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? environment("PROCESSOR_IDENTIFIER")
            : null;
        var trimmed = (name ?? "").Trim();
        return trimmed.Length is > 0 and <= BenchmarkHost.MaximumVersion ? trimmed : null;
    }
}
