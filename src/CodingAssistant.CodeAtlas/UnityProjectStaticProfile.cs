using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

public sealed record UnityStaticFileSummary(string Path, string Kind, string Sha256, int Characters);

public sealed record UnityPackageReference(string Id, string RequestedVersion, string? LockedVersion,
    string? Source, bool HasIntegrityHash, bool Locked);

public sealed record UnityStaticFinding(string Code, string Severity, string Path, string Detail);

public sealed record UnityProjectStaticReport(
    string ProfileId, string SourceRevision, string? SourceSha256, string Status,
    string VerificationStatus, bool ExecutionAvailable, string? EditorVersion,
    int FileCount, IReadOnlyList<UnityStaticFileSummary> Files,
    IReadOnlyList<UnityPackageReference> Packages, IReadOnlyList<UnityStaticFinding> Findings);

/// <summary>
/// Bounded, model-free inspection of Unity project data. It reads names and UTF-8 text only;
/// it never starts Unity, imports packages, evaluates scripts or treats serialized YAML as authority.
/// </summary>
public static class UnityProjectStaticProfile
{
    public const string ProfileId = "unity-static-v1";
    public const string NotRuntimeVerified = "NOT_RUNTIME_VERIFIED";
    public const int MaxFiles = 512;
    public const int MaxFileCharacters = 256 * 1024;
    public const int MaxTotalCharacters = 4 * 1024 * 1024;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex EditorVersion = new(
        @"^m_EditorVersion:\s*(?<version>[^\r\n]{1,80})$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline, RegexTimeout);

    public static UnityProjectStaticReport Inspect(IReadOnlyList<GuideFile> files, string sourceRevision)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRevision);

        var findings = new List<UnityStaticFinding>();
        var summaries = new List<UnityStaticFileSummary>();
        var packages = new List<UnityPackageReference>();
        var byPath = new Dictionary<string, GuideFile>(StringComparer.OrdinalIgnoreCase);
        var totalCharacters = 0L;

        void Add(string code, string severity, string path, string detail)
        {
            if (findings.Count < 30)
                findings.Add(new(code, severity, path, detail));
        }

        if (files.Count == 0)
        {
            return Report(sourceRevision, null, "NO_SAVED_SOURCE", 0, summaries, packages,
                [new("NO_SAVED_SOURCE", "Error", "", "No saved project files are available for static inspection.")]);
        }

        if (files.Count > MaxFiles)
            Add("UNITY_SOURCE_BOUNDS_EXCEEDED", "Error", "", "The Unity profile accepts at most 512 files.");

        foreach (var file in files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (!SafePath(file.Path))
            {
                Add("UNSAFE_SOURCE_PATH", "Error", "", "A source path is absolute, traverses a parent, or contains an invalid segment.");
                continue;
            }

            if (!byPath.TryAdd(file.Path, file))
            {
                Add("DUPLICATE_SOURCE_PATH", "Error", file.Path, "A source path occurs more than once, ignoring case.");
                continue;
            }

            if (file.Content.Length > MaxFileCharacters)
            {
                Add("UNITY_FILE_TOO_LARGE", "Error", file.Path, "A Unity profile file exceeds the 256 KiB limit.");
                continue;
            }

            totalCharacters += file.Content.Length;
            if (totalCharacters > MaxTotalCharacters)
                Add("UNITY_SOURCE_BOUNDS_EXCEEDED", "Error", "", "Unity project text exceeds the 4 MiB inspection budget.");

            var kind = Kind(file.Path);
            if (kind is not null)
            {
                summaries.Add(new(file.Path, kind, Sha256Hex.Of(file.Content).Value, file.Content.Length));
                if (kind is "Scene" or "Prefab" or "SerializedAsset" && file.Content.Contains('\0'))
                    Add("HOSTILE_SERIALIZED_DATA", "Error", file.Path,
                        "Serialized Unity data contains a NUL character and is not parsed.");
            }
        }

        var versionMatch = byPath.TryGetValue("ProjectSettings/ProjectVersion.txt", out var versionFile)
            ? EditorVersion.Match(versionFile.Content)
            : null;
        var projectVersion = versionMatch is { Success: true } &&
            !string.IsNullOrWhiteSpace(versionMatch.Groups["version"].Value)
            ? versionMatch.Groups["version"].Value.Trim() : null;
        var manifest = byPath.TryGetValue("Packages/manifest.json", out var packageManifest)
            ? ParseObject(packageManifest, "INVALID_PACKAGE_MANIFEST", Add)
            : null;
        var lockFile = byPath.TryGetValue("Packages/packages-lock.json", out var packageLock)
            ? ParseObject(packageLock, "INVALID_PACKAGE_LOCK", Add)
            : null;

        var hasUnityMarker = projectVersion is { Length: > 0 } || manifest is not null ||
            byPath.Keys.Any(path => path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase));
        if (!hasUnityMarker)
        {
            return Report(sourceRevision, null, "NOT_UNITY_PROJECT", summaries.Count, summaries, packages, findings);
        }

        if (projectVersion is null)
            Add("MISSING_UNITY_EDITOR_VERSION", "Error", "ProjectSettings/ProjectVersion.txt",
                "The project does not declare an exact Unity editor version.");

        if (manifest is null)
        {
            Add("MISSING_PACKAGE_MANIFEST", "Error", "Packages/manifest.json",
                "The Unity project has no readable package manifest.");
        }
        else
        {
            var dependencies = manifest.Value.TryGetProperty("dependencies", out var dependencyObject) &&
                dependencyObject.ValueKind == JsonValueKind.Object
                ? dependencyObject.EnumerateObject().ToArray()
                : [];
            var lockedDependencies = LockEntries(lockFile);
            foreach (var dependency in dependencies.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                var requested = dependency.Value.ValueKind == JsonValueKind.String
                    ? dependency.Value.GetString() ?? ""
                    : "";
                if (!lockedDependencies.TryGetValue(dependency.Name, out var locked))
                {
                    Add("PACKAGE_NOT_LOCKED", "Error", "Packages/packages-lock.json",
                        "A declared Unity package has no matching lock entry.");
                    packages.Add(new(dependency.Name, requested, null, null, false, false));
                    continue;
                }

                var source = locked.TryGetProperty("source", out var sourceValue) &&
                    sourceValue.ValueKind == JsonValueKind.String ? sourceValue.GetString() : null;
                var lockedVersion = locked.TryGetProperty("version", out var versionValue) &&
                    versionValue.ValueKind == JsonValueKind.String ? versionValue.GetString() : null;
                var hasHash = locked.TryGetProperty("hash", out var hashValue) &&
                    hashValue.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(hashValue.GetString());
                packages.Add(new(dependency.Name, requested, lockedVersion, source, hasHash, true));
                if (source is not null && source is not "registry")
                    Add("PACKAGE_SOURCE_REVIEW_REQUIRED", "Warning", "Packages/packages-lock.json",
                        "A package uses a non-registry source and needs owner review.");
                if (source == "registry" && !hasHash)
                    Add("PACKAGE_INTEGRITY_UNPINNED", "Warning", "Packages/packages-lock.json",
                        "A registry package has no recorded integrity hash.");
            }
        }

        if (lockFile is null)
            Add("PACKAGE_PROVENANCE_MISSING", "Warning", "Packages/packages-lock.json",
                "Package versions and sources cannot be fully proven without the lock file.");

        if (!byPath.Keys.Any(path => path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)))
            Add("NO_SCENE_FILES", "Warning", "Assets/", "No Unity scene file was included in the saved snapshot.");

        var status = findings.Any(finding => finding.Severity == "Error")
            ? "UNITY_STATIC_INCOMPLETE" : "UNITY_STATIC_REVIEW";
        return Report(sourceRevision, projectVersion, status, summaries.Count, summaries, packages, findings);
    }

    private static UnityProjectStaticReport Report(string revision, string? version, string status, int count,
        IReadOnlyList<UnityStaticFileSummary> files, IReadOnlyList<UnityPackageReference> packages,
        IReadOnlyList<UnityStaticFinding> findings) => new(ProfileId, revision,
        files.Count == 0 ? null : Sha256Hex.Of(string.Join("\n", files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.Path + "\t" + file.Sha256))).Value, status, NotRuntimeVerified, false, version,
        count, files, packages, findings);

    private static JsonElement? ParseObject(GuideFile file, string code, Action<string, string, string, string> add)
    {
        try
        {
            using var document = JsonDocument.Parse(file.Content);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.Clone()
                : throw new JsonException();
        }
        catch (JsonException)
        {
            add(code, "Error", file.Path, "The Unity package metadata must be a JSON object.");
            return null;
        }
    }

    private static Dictionary<string, JsonElement> LockEntries(JsonElement? lockFile)
    {
        if (lockFile is not { } root || !root.TryGetProperty("dependencies", out var dependencies) ||
            dependencies.ValueKind != JsonValueKind.Object)
            return new(StringComparer.Ordinal);
        return dependencies.EnumerateObject().ToDictionary(item => item.Name, item => item.Value.Clone(),
            StringComparer.Ordinal);
    }

    private static bool SafePath(string path) => path.Length is > 0 and <= 240 &&
        !path.StartsWith('/') && !path.Contains('\\') && !path.Contains(':') &&
        !path.Any(char.IsControl) && path.Split('/').All(part => part.Length is > 0 and <= 100 && part is not ("." or ".."));

    private static string? Kind(string path)
    {
        if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return "CSharpScript";
        if (path.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase))
            return "AssemblyDefinition";
        if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            return "Scene";
        if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            return "Prefab";
        if (path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            return "SerializedAsset";
        if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
            return "AssetMetadata";
        if (path.Equals("Packages/manifest.json", StringComparison.OrdinalIgnoreCase))
            return "PackageManifest";
        if (path.Equals("Packages/packages-lock.json", StringComparison.OrdinalIgnoreCase))
            return "PackageLock";
        if (path.Equals("ProjectSettings/ProjectVersion.txt", StringComparison.OrdinalIgnoreCase))
            return "EditorVersion";
        return null;
    }
}
