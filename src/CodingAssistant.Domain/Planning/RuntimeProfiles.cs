namespace CodingAssistant.Domain.Planning;

public sealed record RuntimeResourceCeilings(
    int MaxMemoryMib, int MaxCpuSeconds, int MaxProcesses, int MaxWallSeconds);

public sealed record RuntimeProfileDescriptor(
    int SchemaVersion,
    string Id,
    string Version,
    string Description,
    string QualificationStatus,
    bool ExecutableViaRegistry,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> SourceExtensions,
    IReadOnlyList<string> HostPlatforms,
    string? ToolchainImageDigest,
    string? EvaluatorImageDigest,
    string DependencyPolicy,
    IReadOnlyList<string> RequiredIndependentTests,
    RuntimeResourceCeilings? ResourceCeilings,
    string SecurityPolicy,
    string QualificationEvidence);

/// <summary>
/// Planning-only runtime descriptions, carried over verbatim from v1. They are never executable
/// admissions: <see cref="RuntimeProfileDescriptor.ExecutableViaRegistry"/> is false for every entry.
/// </summary>
public static class RuntimeProfiles
{
    public const int SchemaVersion = 1;
    private static IReadOnlyList<string> ReadOnly(params string[] items) =>
        Array.AsReadOnly(items);

    private static readonly IReadOnlyList<RuntimeProfileDescriptor> Entries =
        Array.AsReadOnly(new[]
        {
            new RuntimeProfileDescriptor(
                SchemaVersion, "static-web", "0.1.0",
                "Offline HTML/CSS/JavaScript + independent Chromium verification",
                // Verification lane qualified (owner-host trusted integrated pass);
                // ExecutableViaRegistry stays false so this opens no execution.
                "QUALIFIED", false,
                ReadOnly("HTML", "CSS", "JavaScript"),
                ReadOnly(".html", ".css", ".js", ".json"),
                ReadOnly("Linux (planned)", "Windows (separate future qualification)"),
                "sha256:766137e2d9caad4744187e53cdc89320ba6f2eb57cff097374020944b44dd0a9",
                "sha256:766137e2d9caad4744187e53cdc89320ba6f2eb57cff097374020944b44dd0a9",
                "No automatic package downloads",
                ReadOnly("Linked asset integrity", "JavaScript syntax",
                    "Chromium mouse and keyboard behavior", "History persistence",
                    "Adversarial isolation and cleanup"),
                null, "No executor, guest, shell or network access is implemented",
                "Owner Windows WINDOWS_TRUSTED_INTEGRATED_EVALUATOR_PASS (2026-11-28); trusted fixtures only; not executable until the #76 execution adapter is qualified"),
            new RuntimeProfileDescriptor(
                SchemaVersion, "node-server", "0.1.0",
                "Proposed server-backed Node.js profile (Express and compatible servers)",
                "UNQUALIFIED", false,
                ReadOnly("JavaScript", "TypeScript"),
                ReadOnly(".js", ".ts", ".json", ".html", ".css", ".md"),
                ReadOnly("Windows (unqualified)", "Linux (unqualified)"),
                null, null,
                "No automatic npm installs, downloads or outbound network",
                ReadOnly("Declared package dependencies and lockfile provenance",
                    "Node runtime/build tests", "HTTP integration tests",
                    "Adversarial isolation and disposable workspace cleanup"),
                null,
                "No node-server executor, sandbox admission or runtime authority",
                "No owner-host qualification. Source inspection only."),
            new RuntimeProfileDescriptor(
                SchemaVersion, "legacy-dotnet-pilot", "0.1.0",
                "Existing narrow, pinned C#/.csproj task coding pilot; NOT general .NET support",
                "LEGACY_SCOPED_PILOT_ONLY", false,
                ReadOnly("C#"), ReadOnly(".cs", ".csproj"),
                ReadOnly("Qualified Linux pilot only; Windows executable admission disabled"),
                null, null, "Existing pinned, offline M1 pilot policy only",
                ReadOnly("Existing M1 scoped qualification; not general project verification"),
                null, "No new permissions; existing M1 exact-scope checks remain authoritative",
                "docs/milestones/m1/M1_TASK_PROJECT_PILOT.md and docs/SECURITY.md")
        });

    public static IReadOnlyList<RuntimeProfileDescriptor> List() => Entries;

    public static RuntimeProfileDescriptor? Find(string? id) =>
        Entries.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
}
