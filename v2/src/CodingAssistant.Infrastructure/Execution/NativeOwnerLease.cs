using CodingAssistant.Domain;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Exclusive owner-private database-directory lease. The OS releases the handle on process death;
/// the lock file is never deleted. Acquiring the lease establishes neither cleanup nor execution authority.
/// Unix file sharing is used only for model-free persistence controls; native execution remains Windows-only.
/// No protection against a malicious same-account process or administrator is asserted.</summary>
internal sealed class NativeOwnerLease : IDisposable
{
    internal const string FileName = "pilot-native-owner.lock";
    private readonly FileStream _stream;
    private readonly string _directory;

    private NativeOwnerLease(FileStream stream, string directory)
    {
        _stream = stream;
        _directory = directory;
    }

    internal static NativeOwnerLease AcquireFor(AppDbContext context) => Acquire(DatabaseDirectory(context));

    internal void RequireFor(AppDbContext context) => RequireDirectory(DatabaseDirectory(context));

    private static string DatabaseDirectory(AppDbContext context)
    {
        var builder = new SqliteConnectionStringBuilder(context.Database.GetDbConnection().ConnectionString);
        if (!Path.IsPathFullyQualified(builder.DataSource) ||
            Path.GetFileName(builder.DataSource) != SqliteDatabase.FileName)
        {
            throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
        }

        return Path.GetDirectoryName(builder.DataSource)
            ?? throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
    }

    private static string CanonicalDirectory(string directory)
    {
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (OperatingSystem.IsWindows() && !System.Text.RegularExpressions.Regex.IsMatch(
                Path.GetPathRoot(full) ?? "", @"^[A-Za-z]:\\\z"))
        {
            throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
        }

        for (DirectoryInfo? current = new DirectoryInfo(full); current is not null; current = current.Parent)
        {
            if (!current.Exists || current.LinkTarget is not null ||
                (current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
            }
        }

        return full;
    }

    internal static NativeOwnerLease Acquire(string directory)
    {
        FileStream? stream = null;
        try
        {
            var full = CanonicalDirectory(directory);
            PrivateDataDirectory.Ensure(full);
            var path = Path.Combine(full, FileName);
            PrivateDataDirectory.ValidateFile(path);
            var options = new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            stream = new FileStream(path, options);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
            }

            var lease = new NativeOwnerLease(stream, full);
            stream = null;
            return lease;
        }
        catch (IOException)
        {
            throw new DomainException(ErrorCode.PilotNativeOwnerLeaseUnavailable);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new DomainException(ErrorCode.PilotNativeOwnerDirectoryInvalid);
        }
        finally
        {
            stream?.Dispose();
        }
    }

    internal void RequireDirectory(string directory)
    {
        try
        {
            var full = CanonicalDirectory(directory);
            if (_stream.SafeFileHandle.IsClosed || _stream.SafeFileHandle.IsInvalid ||
                !string.Equals(full, _directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new DomainException(ErrorCode.PilotNativeOwnerLeaseUnavailable);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new DomainException(ErrorCode.PilotNativeOwnerLeaseUnavailable);
        }
    }

    public void Dispose() => _stream.Dispose();
}
