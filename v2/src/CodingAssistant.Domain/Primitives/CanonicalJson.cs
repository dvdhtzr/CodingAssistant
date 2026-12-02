using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CodingAssistant.Domain.Primitives;

/// <summary>
/// Deterministic JSON for binding hashes (approvals, admissions, evidence).
/// Object properties are sorted by ordinal name, there is no insignificant whitespace,
/// and string escaping uses one fixed encoder. This is the only supported way to
/// compute a binding hash; golden-value tests freeze its output.
/// </summary>
public static class CanonicalJson
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.Default,
    };

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.Default,
    };

    /// <summary>Serializes <paramref name="value"/> with camelCase names, then canonicalizes it.</summary>
    public static byte[] Serialize<T>(T value)
    {
        using var document = JsonSerializer.SerializeToDocument(value, SerializerOptions);
        return Canonicalize(document.RootElement);
    }

    /// <summary>Canonicalizes an existing JSON document. Duplicate property names are rejected.</summary>
    public static byte[] Canonicalize(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            Write(writer, element);
        }

        return buffer.WrittenSpan.ToArray();
    }

    public static Sha256Hex Hash<T>(T value) => Sha256Hex.Of(Serialize(value));

    private static void Write(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(writer, element);
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static void WriteObject(Utf8JsonWriter writer, JsonElement element)
    {
        var properties = element.EnumerateObject().ToList();
        properties.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        for (var i = 1; i < properties.Count; i++)
        {
            if (properties[i].Name == properties[i - 1].Name)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        writer.WriteStartObject();
        foreach (var property in properties)
        {
            writer.WritePropertyName(property.Name);
            Write(writer, property.Value);
        }

        writer.WriteEndObject();
    }
}
