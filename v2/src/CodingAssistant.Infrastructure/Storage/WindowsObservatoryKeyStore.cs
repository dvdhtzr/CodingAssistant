using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Application.Observatory;

namespace CodingAssistant.Infrastructure.Storage;

/// <summary>Separate from owner authentication. Never creates or replaces a key on read.
/// Production requires an explicit one-time initialization receipt.</summary>
internal sealed class WindowsObservatoryKeyStore(string privateDataDirectory, bool requireInitializationReceipt = false)
    : IObservatoryKeyStatus
{
    internal const string FileName = "observatory-capture-key.dpapi";
    internal const string ReceiptName = "observatory-capture-key.initialized";
    private const int MaxProtectedBytes = 4096;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CodingAssistant|observatory-capture-key|v2|1");

    internal void InitializeOnce()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Protected Observatory keys require Windows.");
        }

        var directory = Path.GetFullPath(privateDataDirectory);
        PrivateDataDirectory.Ensure(directory);
        var path = Path.Combine(directory, FileName);
        var receipt = Path.Combine(directory, ReceiptName);
        PrivateDataDirectory.ValidateFile(path);
        PrivateDataDirectory.ValidateFile(receipt);
        if (File.Exists(path) || File.Exists(receipt))
        {
            throw new InvalidOperationException("Existing key or initialization receipt; no replacement allowed.");
        }

        // Burn the one-time receipt BEFORE creating the key. A failed or interrupted
        // initialization is deliberately unavailable, never an automatic retry/rekey.
        using (var stream = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.WriteByte(1);
            stream.Flush(flushToDisk: true);
        }

        PrivateDataDirectory.ValidateFile(receipt);
        Create();
    }

    public bool IsAvailable()
    {
        try
        {
            var key = Open();
            CryptographicOperations.ZeroMemory(key);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal void Create()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Protected Observatory keys require Windows.");
        }

        var directory = Path.GetFullPath(privateDataDirectory);
        PrivateDataDirectory.Ensure(directory);
        var path = Path.Combine(directory, FileName);
        PrivateDataDirectory.ValidateFile(path);
        var staging = Path.Combine(directory, "observatory-key-" + Guid.NewGuid().ToString("N") + ".tmp");
        var key = RandomNumberGenerator.GetBytes(ObservatoryCaptureCipher.KeyBytes);
        byte[]? protectedBytes = null;
        try
        {
            protectedBytes = ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser);
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(protectedBytes);
                stream.Flush(flushToDisk: true);
            }

            PrivateDataDirectory.ValidateFile(staging);
            File.Move(staging, path); // No overwrite, including a concurrent creator.
            PrivateDataDirectory.ValidateFile(path);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (protectedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(protectedBytes);
            }

            if (File.Exists(staging))
            {
                File.Delete(staging);
            }
        }
    }

    /// <summary>Caller owns the returned key and must zero it. Missing/corrupt keys fail closed.</summary>
    internal byte[] Open()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Protected Observatory keys require Windows.");
        }

        var directory = Path.GetFullPath(privateDataDirectory);
        PrivateDataDirectory.Ensure(directory);
        var path = Path.Combine(directory, FileName);
        PrivateDataDirectory.ValidateFile(path);
        if (requireInitializationReceipt)
        {
            var receipt = Path.Combine(directory, ReceiptName);
            PrivateDataDirectory.ValidateFile(receipt);
            using var initialized = new FileStream(receipt, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (initialized.Length != 1 || initialized.ReadByte() != 1)
            {
                throw new CryptographicException("Invalid protected Observatory initialization receipt.");
            }
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 20 or > MaxProtectedBytes)
        {
            throw new CryptographicException("Invalid protected Observatory key.");
        }

        var protectedBytes = new byte[(int)stream.Length];
        try
        {
            stream.ReadExactly(protectedBytes);
            var key = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            if (key.Length != ObservatoryCaptureCipher.KeyBytes)
            {
                CryptographicOperations.ZeroMemory(key);
                throw new CryptographicException("Invalid protected Observatory key.");
            }

            return key;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }
}
