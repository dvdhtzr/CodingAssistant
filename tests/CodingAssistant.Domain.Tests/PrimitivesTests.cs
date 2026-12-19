using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class Sha256HexTests
{
    [Fact]
    public void Of_matches_the_standard_test_vector()
    {
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            Sha256Hex.Of("abc").Value);
    }

    [Theory]
    [InlineData("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD")]
    [InlineData("ba7816bf")]
    [InlineData("")]
    [InlineData(null)]
    public void Parse_rejects_anything_but_64_lowercase_hex(string? value)
    {
        var error = Assert.Throws<DomainException>(() => Sha256Hex.Parse(value));
        Assert.Equal(ErrorCode.InvalidInput, error.Error);
    }
}

public sealed class HexIdTests
{
    [Fact]
    public void New_ids_are_valid_and_distinct()
    {
        var first = ProjectId.New();
        var second = ProjectId.New();

        Assert.True(HexId.IsValid(first.Value));
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData("0123456789ABCDEF0123456789abcdef")]
    [InlineData("0123456789abcdef")]
    [InlineData("../../etc/passwd")]
    public void Parse_rejects_invalid_ids(string value)
    {
        var error = Assert.Throws<DomainException>(() => ProjectId.Parse(value));
        Assert.Equal(ErrorCode.InvalidId, error.Error);
    }
}

public sealed class CanonicalJsonTests
{
    private sealed record Binding(string Subject, int Revision, string[] Files, Nested Detail);

    private sealed record Nested(bool Approved, string? Note);

    [Fact]
    public void Properties_are_sorted_and_whitespace_removed()
    {
        var bytes = CanonicalJson.Serialize(new Binding("plan", 3, ["b.cs", "a.cs"], new Nested(true, null)));

        Assert.Equal(
            """{"detail":{"approved":true,"note":null},"files":["b.cs","a.cs"],"revision":3,"subject":"plan"}""",
            Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void Input_property_order_does_not_change_the_result()
    {
        using var first = JsonDocument.Parse("""{ "b": 1, "a": { "y": [1, 2], "x": "é" } }""");
        using var second = JsonDocument.Parse("""{"a":{"x":"é","y":[1,2]},"b":1}""");

        Assert.Equal(CanonicalJson.Canonicalize(first.RootElement), CanonicalJson.Canonicalize(second.RootElement));
    }

    [Fact]
    public void Hash_golden_value_is_stable()
    {
        // Changing this value invalidates every stored binding hash. Do not update it casually.
        var hash = CanonicalJson.Hash(new Binding("plan", 3, ["b.cs", "a.cs"], new Nested(true, null)));

        Assert.Equal(Sha256Hex.Of(
            """{"detail":{"approved":true,"note":null},"files":["b.cs","a.cs"],"revision":3,"subject":"plan"}"""),
            hash);
    }

    [Fact]
    public void Duplicate_property_names_are_rejected()
    {
        using var document = JsonDocument.Parse("""{"a":1,"a":2}""");

        var error = Assert.Throws<DomainException>(() => CanonicalJson.Canonicalize(document.RootElement));
        Assert.Equal(ErrorCode.InvalidInput, error.Error);
    }
}

public sealed class StateMachineTests
{
    private enum Light
    {
        Red,
        Green,
        Amber,
        Off,
    }

    private static readonly StateMachine<Light> Machine = new([
        (Light.Red, Light.Green),
        (Light.Green, Light.Amber),
        (Light.Amber, Light.Red),
        (Light.Red, Light.Off),
    ]);

    [Fact]
    public void Declared_transitions_are_allowed()
    {
        Assert.Equal(Light.Green, Machine.Move(Light.Red, Light.Green));
    }

    [Fact]
    public void Undeclared_transitions_are_rejected()
    {
        var error = Assert.Throws<DomainException>(() => Machine.Move(Light.Green, Light.Red));
        Assert.Equal(ErrorCode.InvalidState, error.Error);
    }

    [Fact]
    public void States_without_outgoing_transitions_are_terminal()
    {
        Assert.Equal([Light.Off], Machine.Terminal);
    }
}

public sealed class ErrorCodeTests
{
    [Fact]
    public void Catalogue_codes_are_unique_and_upper_snake_case()
    {
        Assert.NotEmpty(ErrorCode.All);
        Assert.Equal(ErrorCode.All.Count, ErrorCode.All.Select(e => e.Code).Distinct().Count());
        Assert.All(ErrorCode.All, e => Assert.Matches("^[A-Z][A-Z_]{1,59}$", e.Code));
    }
}
