namespace CodingAssistant.Infrastructure.Storage;

/// <summary>Another running copy already owns the data directory.</summary>
public sealed class DataDirectoryInUseException()
    : InvalidOperationException("CodingAssistant is already running with this data directory.");

/// <summary>
/// Allows one running process per data directory. Startup recovery treats every unfinished job
/// as abandoned, so a second process must be refused before it migrates or recovers anything.
/// The operating system releases the lock when the process ends, even after a crash.
/// </summary>
public sealed class DataDirectoryLease(string dataDirectory) : IDisposable
{
    public const string FileName = "codingassistant-v2.lock";

    private readonly string _path = Path.Combine(Path.GetFullPath(dataDirectory), FileName);
    private FileStream? _held;

    /// <summary>Takes the lease or throws <see cref="DataDirectoryInUseException"/>. The directory must already exist.</summary>
    public void Acquire()
    {
        if (_held is not null)
        {
            return;
        }

        PrivateDataDirectory.ValidateFile(_path);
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

        try
        {
            _held = new FileStream(_path, options);
        }
        catch (IOException exception) when (IsHeldElsewhere(exception))
        {
            throw new DataDirectoryInUseException();
        }
    }

    // The file is left in place: deleting it could remove a lock another process has just taken.
    public void Dispose()
    {
        _held?.Dispose();
        _held = null;
    }

    // Windows: ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION. Unix: EWOULDBLOCK (11 on Linux, 35 on macOS).
    private static bool IsHeldElsewhere(IOException exception) => OperatingSystem.IsWindows()
        ? (exception.HResult & 0xFFFF) is 32 or 33
        : exception.HResult is 11 or 35;
}
