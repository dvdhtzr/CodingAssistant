using System.Security.Cryptography;

namespace CodingAssistant.Domain.Primitives;

/// <summary>Validation and generation for 32-character lowercase hex identifiers.</summary>
public static class HexId
{
    public const int Length = 32;

    public static bool IsValid(string? value) =>
        value is { Length: Length } && IsLowerHex(value);

    public static string Require(string? value) =>
        IsValid(value) ? value! : throw new DomainException(ErrorCode.InvalidId);

    public static string New() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(Length / 2));

    internal static bool IsLowerHex(string value)
    {
        foreach (var c in value)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Identifies a project (v1: "task").</summary>
public readonly record struct ProjectId(string Value)
{
    public static ProjectId New() => new(HexId.New());

    public static ProjectId Parse(string? value) => new(HexId.Require(value));

    public override string ToString() => Value;
}

/// <summary>Identifies a durable background job.</summary>
public readonly record struct JobId(string Value)
{
    public static JobId New() => new(HexId.New());

    public static JobId Parse(string? value) => new(HexId.Require(value));

    public override string ToString() => Value;
}
