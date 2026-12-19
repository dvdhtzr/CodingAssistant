using System.Security.Cryptography;

namespace CodingAssistant.Host.Security;

/// <summary>The persistent owner credential, held in memory as bytes for constant-time comparison.</summary>
public sealed class OwnerToken(string hex)
{
    private readonly byte[] _key = Convert.FromHexString(hex);

    public byte[] Key => _key;

    public static bool IsWellFormed(string? token) =>
        token is { Length: 64 } && token.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    public bool Matches(string token) =>
        IsWellFormed(token) && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(token), _key);
}
