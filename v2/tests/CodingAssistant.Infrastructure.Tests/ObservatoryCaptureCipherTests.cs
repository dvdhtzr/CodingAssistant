using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class ObservatoryCaptureCipherTests
{
    [Fact]
    public void Cipher_authenticates_identity_and_all_envelope_bytes()
    {
        var bytes = Encoding.UTF8.GetBytes("synthetic capture canary");
        var key = RandomNumberGenerator.GetBytes(32);
        var otherKey = RandomNumberGenerator.GetBytes(32);
        var now = DateTimeOffset.UtcNow;
        var identity = new CaptureIdentity(ProjectId.New(), HexId.New(), HexId.New(), 1, null, 1,
            RecordingLevel.FullProtocol, CaptureClassification.Context, now, now.AddDays(7), true, false, bytes.Length);
        try
        {
            var encrypted = ObservatoryCaptureCipher.Encrypt(identity, bytes, key);
            var second = ObservatoryCaptureCipher.Encrypt(identity, bytes, key);
            Assert.False(encrypted.Nonce.SequenceEqual(second.Nonce));
            Assert.False(encrypted.Ciphertext.SequenceEqual(bytes));
            var decrypted = ObservatoryCaptureCipher.Decrypt(identity, encrypted, key);
            try
            {
                Assert.Equal(bytes, decrypted);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(decrypted);
            }

            CaptureIdentity[] substitutions =
            [
                identity with { ProjectId = ProjectId.New() },
                identity with { CaptureId = HexId.New() },
                identity with { InvocationId = HexId.New() },
                identity with { Round = 2 },
                identity with { PolicyRevision = 2 },
                identity with { Level = RecordingLevel.Detailed },
                identity with { Classification = CaptureClassification.Response },
                identity with { CreatedUtc = now.AddTicks(1) },
                identity with { ExpiresUtc = now.AddDays(6) },
                identity with { Redacted = false },
                identity with { Truncated = true },
            ];
            foreach (var substituted in substitutions)
            {
                Assert.ThrowsAny<CryptographicException>(() => ObservatoryCaptureCipher.Decrypt(substituted, encrypted, key));
            }

            Assert.ThrowsAny<CryptographicException>(() => ObservatoryCaptureCipher.Decrypt(identity, encrypted, otherKey));
            static byte[] Flip(byte[] input)
            {
                var copy = input.ToArray();
                copy[0] ^= 1;
                return copy;
            }

            Assert.ThrowsAny<CryptographicException>(() => ObservatoryCaptureCipher.Decrypt(identity,
                encrypted with { Nonce = Flip(encrypted.Nonce) }, key));
            Assert.ThrowsAny<CryptographicException>(() => ObservatoryCaptureCipher.Decrypt(identity,
                encrypted with { Tag = Flip(encrypted.Tag) }, key));
            Assert.ThrowsAny<CryptographicException>(() => ObservatoryCaptureCipher.Decrypt(identity,
                encrypted with { Ciphertext = Flip(encrypted.Ciphertext) }, key));
            Assert.ThrowsAny<CryptographicException>(() => ObservatoryCaptureCipher.Decrypt(identity,
                encrypted with { Ciphertext = [] }, key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(otherKey);
        }
    }

    [Fact]
    public async Task Windows_key_is_separate_reopenable_and_never_silently_replaced()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows CurrentUser DPAPI qualification.");
            return;
        }

        await using var db = new TestDatabase();
        await db.InitializeAsync();
        var store = new WindowsObservatoryKeyStore(db.Directory);
        var path = Path.Combine(db.Directory, WindowsObservatoryKeyStore.FileName);
        Assert.Throws<FileNotFoundException>(() => store.Open());
        Assert.False(File.Exists(path));
        store.Create();
        var key = store.Open();
        try
        {
            var reopened = new WindowsObservatoryKeyStore(db.Directory).Open();
            try
            {
                Assert.Equal(key, reopened);
                Assert.Equal(32, key.Length);
                Assert.False(File.ReadAllBytes(path).AsSpan().IndexOf(key) >= 0);
                Assert.ThrowsAny<IOException>(() => store.Create());
                var unchanged = store.Open();
                try
                {
                    Assert.Equal(key, unchanged);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(unchanged);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(reopened);
            }

            Assert.False(File.Exists(Path.Combine(db.Directory, "owner-token.dpapi")));
            var invalid = new byte[64];
            await File.WriteAllBytesAsync(path, invalid, TestContext.Current.CancellationToken);
            Assert.ThrowsAny<CryptographicException>(() => store.Open());
            Assert.Equal(invalid, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
            Assert.ThrowsAny<IOException>(() => store.Create());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    [Fact]
    public void Unsupported_platform_cannot_create_or_read_key()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Non-Windows protected key refusal.");
            return;
        }

        var directory = Path.Combine(Path.GetTempPath(), "ca-observatory-disabled-" + Guid.NewGuid().ToString("N"));
        var store = new WindowsObservatoryKeyStore(directory);
        Assert.Throws<PlatformNotSupportedException>(() => store.Create());
        Assert.Throws<PlatformNotSupportedException>(() => store.Open());
        Assert.False(Directory.Exists(directory));
    }
}
