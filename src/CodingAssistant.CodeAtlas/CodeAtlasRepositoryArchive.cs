using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.CodeAtlas;

/// <summary>
/// Pure, bounded import of a commit-pinned GitHub ZIP archive. This parser
/// never extracts files to disk or executes source. Imported paths are data,
/// not executable instructions, command arguments or filesystem targets.
/// </summary>
/// <summary>
/// How many archive entries were left out, by reason. Every count is of whole
/// files; the reasons do not overlap, and together they equal
/// <see cref="AtlasArchiveContents.ExcludedFiles"/>.
/// </summary>
public sealed record AtlasExcludedFiles(
    int BuildOrDependencyDirectory, int UnsupportedFileType,
    int OverFileLimit, int TooLarge, int NotUtf8Text)
{
    public int Total => BuildOrDependencyDirectory + UnsupportedFileType +
        OverFileLimit + TooLarge + NotUtf8Text;

    /// <summary>One saved diagnostic per reason that actually applied, largest reason last.</summary>
    public IEnumerable<string> Diagnostics()
    {
        if (BuildOrDependencyDirectory > 0)
            yield return "EXCLUDED_BUILD_OR_DEPENDENCY_DIRECTORY:" + BuildOrDependencyDirectory;
        if (UnsupportedFileType > 0)
            yield return "EXCLUDED_UNSUPPORTED_FILE_TYPE:" + UnsupportedFileType;
        if (OverFileLimit > 0)
            yield return "EXCLUDED_OVER_FILE_LIMIT:" + OverFileLimit;
        if (TooLarge > 0)
            yield return "EXCLUDED_TOO_LARGE:" + TooLarge;
        if (NotUtf8Text > 0)
            yield return "EXCLUDED_NOT_UTF8_TEXT:" + NotUtf8Text;
    }
}

public sealed record AtlasArchiveContents(
    IReadOnlyList<EngineeringSourceFile> Files, int ExcludedFiles,
    IReadOnlyList<string> Diagnostics, AtlasExcludedFiles Excluded);

public static class CodeAtlasRepositoryArchive
{
    public const int MaxArchiveBytes = Domain.Atlas.AtlasImport.MaxArchiveBytes;
    public const int MaxSourceBytes = 10 * 1024 * 1024;
    public const int MaxFileBytes = 192 * 1024;
    public const int MaxIndexedFiles = 750;
    public const int MaxEntries = 15000;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly HashSet<string> Extensions = new(
        [".cs", ".csproj", ".sln", ".slnx", ".props", ".targets",
         ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", ".py",
         ".java", ".go", ".rs", ".cpp", ".cc", ".h", ".hpp",
         ".json", ".html", ".css", ".sql", ".xml", ".razor",
         ".cshtml", ".vue", ".fs", ".fsproj",
         // Unity project data. These files are UTF-8 data for the read-only
         // static profile; they are never imported as executable authority.
         ".asmdef", ".unity", ".prefab", ".asset", ".meta",
         // Documentation and workflow descriptions. They are read so that a
         // README or a pipeline file can be reported; they are data, never
         // instructions, and nothing here acts on their text.
         ".md", ".markdown", ".yml", ".yaml"],
        StringComparer.OrdinalIgnoreCase);
    // Files that name a project's dependencies but share their type with
    // files nobody needs to read, so they are accepted by exact name.
    private static readonly HashSet<string> FileNames = new(
        ["pyproject.toml", "requirements.txt", "go.mod", "Cargo.toml", "ProjectVersion.txt"],
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ExcludedDirectories = new(
        ["node_modules", ".git", ".svn", ".hg", "bin", "obj",
         "dist", "build", ".next", ".nuxt", "coverage",
         "packages", ".venv", "venv", "__pycache__"],
        StringComparer.OrdinalIgnoreCase);

    private static bool SafePath(string path)
    {
        if (path.Length is < 1 or > 240 ||
            path.StartsWith('/') || path.Contains('\\') || path.Contains(':') ||
            path.Any(char.IsControl))
            return false;
        var components = path.Split('/');
        return components.All(segment =>
            segment.Length is > 0 and <= 100 && segment is not ("." or ".."));
    }

    private static string Sha(string value) =>
        Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public static AtlasArchiveContents Parse(byte[] archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (archive.Length is < 22 or > MaxArchiveBytes)
            throw new DomainException(ErrorCode.AtlasArchiveSizeInvalid);
        using var stream = new MemoryStream(archive, false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, false);
        if (zip.Entries.Count is < 1 or > MaxEntries)
            throw new DomainException(ErrorCode.AtlasArchiveEntryLimit);

        var files = new List<EngineeringSourceFile>();
        var diagnostics = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        int inBuildDirectory = 0, unsupportedType = 0, overFileLimit = 0,
            tooLarge = 0, notUtf8 = 0;
        string? archiveRoot = null;
        foreach (var entry in zip.Entries)
        {
            // Unix mode symlinks and other non-regular entries must never
            // be interpreted as source files, even though no extraction occurs.
            var unixKind = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixKind == 0xA000)
                throw new DomainException(ErrorCode.AtlasArchiveSymlinkRejected);
            if (unixKind != 0 && unixKind is not (0x8000 or 0x4000))
                throw new DomainException(ErrorCode.AtlasArchiveEntryInvalid);

            var raw = entry.FullName;
            var separator = raw.IndexOf('/');
            if (separator <= 0 ||
                raw.StartsWith('/') || raw.Contains('\\') ||
                raw.Any(char.IsControl))
                throw new DomainException(ErrorCode.AtlasArchivePathInvalid);
            var root = raw[..separator];
            if (root is "." or ".." || root.Contains(':'))
                throw new DomainException(ErrorCode.AtlasArchivePathInvalid);
            if (archiveRoot is null)
                archiveRoot = root;
            else if (!string.Equals(root, archiveRoot, StringComparison.Ordinal))
                throw new DomainException(ErrorCode.AtlasArchiveRootMismatch);

            if (raw.EndsWith('/'))
                continue;
            var path = raw[(separator + 1)..];
            if (!SafePath(path))
                throw new DomainException(ErrorCode.AtlasArchivePathInvalid);
            var parts = path.Split('/');
            var isUnityPackageMetadata = path.Equals("Packages/manifest.json", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("Packages/packages-lock.json", StringComparison.OrdinalIgnoreCase);
            if (!isUnityPackageMetadata && parts.SkipLast(1).Any(ExcludedDirectories.Contains))
            {
                inBuildDirectory++;
                continue;
            }
            if (!Extensions.Contains(Path.GetExtension(path)) &&
                !FileNames.Contains(parts[^1]))
            {
                unsupportedType++;
                continue;
            }
            if (!seen.Add(path))
                throw new DomainException(ErrorCode.AtlasArchiveDuplicatePath);
            if (files.Count >= MaxIndexedFiles)
            {
                overFileLimit++;
                continue;
            }
            if (entry.Length < 0 || entry.Length > MaxFileBytes ||
                total + entry.Length > MaxSourceBytes)
            {
                tooLarge++;
                continue;
            }
            using var input = entry.Open();
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int size;
            while ((size = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (bytes.Length + size > MaxFileBytes ||
                    total + bytes.Length + size > MaxSourceBytes)
                    throw new DomainException(ErrorCode.AtlasArchiveExpansionLimit);
                bytes.Write(buffer, 0, size);
            }
            string content;
            try
            { content = StrictUtf8.GetString(bytes.ToArray()); }
            catch (DecoderFallbackException)
            {
                notUtf8++;
                continue;
            }
            total += bytes.Length;
            files.Add(new(path, "Imported GitHub source", content,
                Sha(content), "GitHubCommit", ""));
        }

        var excluded = new AtlasExcludedFiles(inBuildDirectory, unsupportedType,
            overFileLimit, tooLarge, notUtf8);
        if (files.Count == 0)
            diagnostics.Add("NO_INDEXABLE_SOURCE");
        if (excluded.Total > 0)
        {
            diagnostics.Add("EXCLUDED_SOURCE_FILES:" + excluded.Total);
            diagnostics.AddRange(excluded.Diagnostics());
        }

        return new(files.AsReadOnly(), excluded.Total, diagnostics.AsReadOnly(), excluded);
    }
}
