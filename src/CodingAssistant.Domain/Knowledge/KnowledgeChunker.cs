using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>An inert excerpt, with offsets into the exact approved UTF-16 source text.</summary>
public sealed record KnowledgeChunk(ProjectId ProjectId, string SourceId, string SourceSha256,
    int Offset, string Text, string TextSha256);

/// <summary>Deterministic bounded chunk projection. Approval and storage belong to the caller.</summary>
public static class KnowledgeChunker
{
    public const int MaximumSourceCharacters = 48_000;
    public const int MaximumChunkCharacters = 1_200;

    public static IReadOnlyList<KnowledgeChunk> Split(ProjectId projectId, string sourceId, string text)
    {
        _ = ProjectId.Parse(projectId.Value);
        _ = HexId.Require(sourceId);
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaximumSourceCharacters)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        // Reject ill-formed UTF-16 before hashing; never create a replacement-character alias.
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length &&
                char.IsLowSurrogate(text[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(text[index]))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        var sourceSha256 = Sha256Hex.Of(text).Value;
        var chunks = new List<KnowledgeChunk>();
        for (var offset = 0; offset < text.Length;)
        {
            var length = Math.Min(MaximumChunkCharacters, text.Length - offset);
            if (offset + length < text.Length)
            {
                // Prefer a nearby line boundary, otherwise preserve the exact character range.
                var newline = text.LastIndexOf('\n', offset + length - 1, length);
                if (newline >= offset + MaximumChunkCharacters / 2)
                {
                    length = newline - offset + 1;
                }
                else if (char.IsHighSurrogate(text[offset + length - 1]))
                {
                    length--;
                }
            }

            var excerpt = text.Substring(offset, length);
            chunks.Add(new(projectId, sourceId, sourceSha256, offset, excerpt, Sha256Hex.Of(excerpt).Value));
            offset += length;
        }

        return chunks.AsReadOnly();
    }
}
