using System.Text;
using System.Text.RegularExpressions;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

/// <summary>
/// An immutable source-only archive bound to a captured scope and its lineage.
/// This is not a reviewed behavioral contract, runtime qualification or execution authority.
/// </summary>
public sealed class StaticWebSourceArchive
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex ArchivePath = new(
        @"\A(?:[A-Za-z0-9_-]+/){0,3}[A-Za-z0-9_-]+\.(?:html|css|js|json)\z",
        RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex DeviceName = new(
        @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
    private readonly byte[] _bytes;

    private StaticWebSourceArchive(StaticWebVerificationScopePreview scope, byte[] bytes)
    {
        _bytes = bytes;
        SourceFingerprint = scope.SourceFingerprint!;
        ScopeSha256 = scope.ScopeSha256!;
        LineageSha256 = scope.LineageSha256!;
        ReviewBindingSha256 = scope.ReviewBindingSha256!;
        ArchiveSha256 = Sha256Hex.Of(bytes).Value;
        BindingSha256 = CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            kind = "static-web-source-archive-v1",
            scope.TaskId,
            scope.EngineeringRunId,
            SourceFingerprint,
            ScopeSha256,
            LineageSha256,
            ReviewBindingSha256,
            ArchiveSha256,
            files = scope.Files,
        }).Value;
    }

    public string SourceFingerprint { get; }
    public string ScopeSha256 { get; }
    public string LineageSha256 { get; }
    public string ReviewBindingSha256 { get; }
    public string ArchiveSha256 { get; }
    public string BindingSha256 { get; }
    public bool ExecutionEnabled => false;
    public byte[] CopyBytes() => (byte[])_bytes.Clone();

    /// <summary>
    /// Use the current owner-host transactional verification reader, not caller-supplied source or lineage.
    /// Currentness is as of that read: future admission must recapture and compare this binding.
    /// </summary>
    public static StaticWebSourceArchive Build(VerificationSource source, string expectedReviewBindingSha256)
    {
        var scope = StaticWebVerificationScope.Preview(source);
        if (scope.Status != "SCOPE_CANDIDATE" || scope.ExecutionEnabled || scope.Blockers.Count != 0 ||
            !Sha256Hex.IsValid(scope.SourceFingerprint) || !Sha256Hex.IsValid(scope.ScopeSha256) ||
            !Sha256Hex.IsValid(scope.LineageSha256) || !Sha256Hex.IsValid(scope.ReviewBindingSha256) ||
            scope.ReviewBindingSha256 != expectedReviewBindingSha256)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        var files = source.State.Sources.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        if (files.Length is < 1 or > EngineeringLimits.MaxDistinctFiles || files.Length != scope.Files.Count ||
            SourceFingerprints.Of(files) != scope.SourceFingerprint)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        var entries = new List<StoredZipEntry>(files.Length);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var totalBytes = 0;
        try
        {
            for (var i = 0; i < files.Length; i++)
            {
                var file = files[i];
                var manifest = scope.Files[i];
                if (!SourceRules.IsSafePath(file.Path) || !ArchivePath.IsMatch(file.Path) ||
                    !paths.Add(file.Path) || file.Path != manifest.Path ||
                    file.Content.Length < 4 || file.Content.Contains('\0') || file.Content[0] == '\uFEFF')
                {
                    throw new DomainException(ErrorCode.SourceScopeChanged);
                }

                ValidateDirectories(file.Path, directories);
                var data = Utf8.GetBytes(file.Content);
                totalBytes += data.Length;
                if (data.Length is < 1 or > 65536 || totalBytes > 160000 || data.Length != manifest.Utf8Bytes ||
                    Sha256Hex.Of(data).Value != manifest.Sha256 || file.Sha256 != manifest.Sha256)
                {
                    throw new DomainException(ErrorCode.SourceScopeChanged);
                }

                entries.Add(new StoredZipEntry(file.Path, data));
            }
        }
        catch (EncoderFallbackException)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        if (!files.Any(f => f.Path == "index.html"))
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        return new StaticWebSourceArchive(scope, DeterministicStoredZip.Write(entries));
    }

    private static void ValidateDirectories(string path, Dictionary<string, string> directories)
    {
        var parts = path.Split('/');
        if (parts.Any(p => DeviceName.IsMatch(p.Split('.')[0])))
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        var prefix = "";
        foreach (var part in parts[..^1])
        {
            prefix = prefix.Length == 0 ? part : prefix + "/" + part;
            if (directories.TryGetValue(prefix, out var existing) && existing != prefix)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            directories[prefix] = prefix;
        }
    }
}
