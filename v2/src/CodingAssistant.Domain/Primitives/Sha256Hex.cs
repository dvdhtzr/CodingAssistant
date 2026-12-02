using System.Security.Cryptography;
using System.Text;

namespace CodingAssistant.Domain.Primitives;

/// <summary>A SHA-256 digest as 64 lowercase hex characters.</summary>
public readonly record struct Sha256Hex
{
    public const int Length = 64;

    private Sha256Hex(string value) => Value = value;

    public string Value { get; }

    public static Sha256Hex Of(ReadOnlySpan<byte> data) =>
        new(Convert.ToHexStringLower(SHA256.HashData(data)));

    /// <summary>Hashes the UTF-8 encoding of <paramref name="text"/>.</summary>
    public static Sha256Hex Of(string text) => Of(Encoding.UTF8.GetBytes(text));

    public static bool IsValid(string? value) =>
        value is { Length: Length } && HexId.IsLowerHex(value);

    public static Sha256Hex Parse(string? value) =>
        IsValid(value) ? new(value!) : throw new DomainException(ErrorCode.InvalidInput);

    public override string ToString() => Value;
}
