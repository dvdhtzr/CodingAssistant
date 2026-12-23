using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution.Repositories;

/// <summary>
/// All files of a downloaded commit, held in memory. Unlike the import for reading, nothing is left out, because a build
/// needs images and other files too. Links and unsafe paths are refused, and nothing is written to this computer.
/// </summary>
internal sealed class RepositoryArchive
{
    private const int MaxEntries = 15000;
    private const long MaxBytes = 200L * 1024 * 1024;

    private sealed record Entry(string Path, byte[] Content, bool Executable);

    private readonly IReadOnlyList<Entry> _files;

    private RepositoryArchive(IReadOnlyList<Entry> files)
    {
        _files = files;
        Fingerprint = Sha256Hex.Of(string.Concat(files.Select(f =>
            Convert.ToHexStringLower(SHA256.HashData(f.Content)) + (f.Executable ? " x " : " - ") + f.Path + "\n"))).Value;
    }

    /// <summary>One hash over every path, its content and whether it may be started. It does not depend on how the archive was packed.</summary>
    public string Fingerprint { get; }

    public bool Contains(string path) => _files.Any(f => f.Path == path);

    public static RepositoryArchive Read(byte[] archive)
    {
        if (archive.Length is < 22 or > AtlasImport.MaxArchiveBytes)
        {
            throw new DomainException(ErrorCode.AtlasArchiveSizeInvalid);
        }

        try
        {
            using var zip = new ZipArchive(new MemoryStream(archive, writable: false), ZipArchiveMode.Read);
            return Read(zip);
        }
        catch (InvalidDataException exception)
        {
            throw new DomainException(ErrorCode.AtlasArchiveEntryInvalid, exception);
        }
    }

    private static RepositoryArchive Read(ZipArchive zip)
    {
        if (zip.Entries.Count is < 1 or > MaxEntries)
        {
            throw new DomainException(ErrorCode.AtlasArchiveEntryLimit);
        }

        var files = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        string? root = null;
        foreach (var entry in zip.Entries)
        {
            var mode = entry.ExternalAttributes >> 16;
            var kind = mode & 0xF000;
            if (kind is not (0 or 0x8000 or 0x4000))
            {
                throw new DomainException(kind == 0xA000 ? ErrorCode.AtlasArchiveSymlinkRejected : ErrorCode.AtlasArchiveEntryInvalid);
            }

            // GitHub puts everything into one folder named after the project and the commit.
            var slash = entry.FullName.IndexOf('/');
            root ??= slash > 0 ? entry.FullName[..slash] : null;
            if (slash <= 0 || entry.FullName[..slash] != root)
            {
                throw new DomainException(ErrorCode.AtlasArchiveRootMismatch);
            }

            var path = entry.FullName[(slash + 1)..];
            if (path.Length == 0 || path.EndsWith('/'))
            {
                continue;
            }

            if (!IsSafe(path))
            {
                throw new DomainException(ErrorCode.AtlasArchivePathInvalid);
            }

            if (!seen.Add(path))
            {
                throw new DomainException(ErrorCode.AtlasArchiveDuplicatePath);
            }

            var content = Content(entry, MaxBytes - total);
            total += content.Length;
            files.Add(new Entry(path, content, (mode & 0x40) != 0));
        }

        return new RepositoryArchive([.. files.OrderBy(f => f.Path, StringComparer.Ordinal)]);
    }

    /// <summary>Reads at most the space that is left, whatever size the archive claims.</summary>
    private static byte[] Content(ZipArchiveEntry entry, long left)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = input.Read(buffer, 0, buffer.Length)) > 0;)
        {
            if (output.Length + read > left)
            {
                throw new DomainException(ErrorCode.AtlasArchiveExpansionLimit);
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    internal static bool IsSafe(string path) => path.Length is > 0 and <= 400 && !path.StartsWith('/') && !path.Contains('\\') &&
        !path.Any(char.IsControl) && path.Split('/').All(part => part.Length is > 0 and <= 200 && part is not ("." or ".."));

    /// <summary>The files as a tar stream below the folder <c>src</c>, for unpacking inside a container.</summary>
    public async Task WriteTarAsync(Stream output, CancellationToken cancellation)
    {
        await using var tar = new TarWriter(output, TarEntryFormat.Pax, leaveOpen: true);
        foreach (var file in _files)
        {
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "src/" + file.Path)
            {
                DataStream = new MemoryStream(file.Content, writable: false),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead |
                    (file.Executable ? UnixFileMode.UserExecute : 0),
            }, cancellation);
        }
    }
}

internal sealed class RepositoryArchiveReader : IRepositoryArchiveReader
{
    public string Fingerprint(byte[] archive) => RepositoryArchive.Read(archive).Fingerprint;
}
