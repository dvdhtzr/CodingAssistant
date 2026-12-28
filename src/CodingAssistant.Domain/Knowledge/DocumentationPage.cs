using System.Text;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// One passage of a documentation page, small enough to be approved as a knowledge source on its own.
/// A long page becomes several of these rather than one oversized source, so that every existing
/// approval, chunking and index rule applies to it unchanged.
/// </summary>
/// <param name="Ordinal">Its place in the page, so two passages under one heading stay distinct.</param>
public sealed record DocumentationExcerpt(IReadOnlyList<string> HeadingPath, string Title, string Text,
    int Ordinal, string TextSha256);

/// <summary>
/// Reads a page into approvable passages and the snapshots that say where each came from. Nothing here
/// fetches: the page text is given to it. The heading path travels with the passage, because a
/// reference sentence without its heading cannot be checked by the person reading the answer.
/// </summary>
public static class DocumentationPage
{
    /// <summary>The chunker identity a snapshot records. Change the behaviour, change this.</summary>
    public const string ChunkerVersion = "heading-chunker.1";

    public const int MaximumExcerpts = 64;

    private const string ParagraphBreak = "\n\n";

    /// <summary>
    /// The page as passages, in reading order. Each one holds whole paragraphs where it can, and is
    /// within the byte limit one approved knowledge source may carry.
    /// </summary>
    public static IReadOnlyList<DocumentationExcerpt> Excerpts(string? html)
    {
        var excerpts = new List<DocumentationExcerpt>();
        foreach (var section in DocumentationHtml.Read(html))
        {
            foreach (var text in Split(section.Text))
            {
                if (excerpts.Count == MaximumExcerpts)
                {
                    throw new DomainException(ErrorCode.InvalidInput);
                }

                excerpts.Add(new DocumentationExcerpt(section.HeadingPath, Title(section.HeadingPath), text,
                    excerpts.Count, Sha256Hex.Of(text).Value));
            }
        }

        return excerpts.Count > 0
            ? excerpts.AsReadOnly()
            : throw new DomainException(ErrorCode.InvalidInput);
    }

    /// <summary>
    /// One snapshot per passage, each checked against the profile it names. The document version is the
    /// version the page states; reading that from the page itself belongs to the fetching stage, so a
    /// caller that only knows the version from the address must pass exactly that.
    /// </summary>
    public static IReadOnlyList<DocumentationSnapshot> Snapshots(DocumentationProfile profile,
        string languageVersion, string url, string documentVersion,
        IReadOnlyList<DocumentationExcerpt> excerpts, DateTimeOffset retrievedUtc,
        DocumentationCacheStatus cacheStatus, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(excerpts);
        var canonical = DocumentationPath.Canonical(profile, languageVersion, url);
        if (excerpts.Count is 0 or > MaximumExcerpts)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var snapshots = new List<DocumentationSnapshot>(excerpts.Count);
        foreach (var excerpt in excerpts)
        {
            var snapshot = new DocumentationSnapshot(profile.Language, languageVersion, profile.ProfileId,
                profile.ProfileVersion, profile.Digest(), url, canonical, retrievedUtc, excerpt.TextSha256,
                documentVersion, excerpt.HeadingPath, profile.Authority, profile.Stability, profile.License,
                cacheStatus, profile.ParserVersion, profile.ChunkerVersion, profile.Framework,
                profile.FrameworkVersion);
            snapshot.Require(profile, now);
            if (profile.ParserVersion != DocumentationHtml.ParserVersion ||
                profile.ChunkerVersion != ChunkerVersion ||
                Sha256Hex.Of(excerpt.Text).Value != excerpt.TextSha256)
            {
                // A profile that asks for another reader is not satisfied by this one.
                throw new DomainException(ErrorCode.InvalidProfile);
            }

            snapshots.Add(snapshot);
        }

        return snapshots.AsReadOnly();
    }

    /// <summary>A passage ready for the existing approval path, with its own title and text.</summary>
    public static KnowledgeSourceDraft Draft(ProjectId projectId, string sourceId, DocumentationExcerpt excerpt,
        string model, string modelDigest)
    {
        ArgumentNullException.ThrowIfNull(excerpt);
        return new KnowledgeSourceDraft(projectId, sourceId, 0, null, excerpt.Title, excerpt.Text,
            model, modelDigest);
    }

    /// <summary>
    /// The passage's title: its own heading, shortened at a word to the length a source title allows.
    /// </summary>
    private static string Title(IReadOnlyList<string> headingPath)
    {
        var heading = headingPath[^1];
        if (heading.Length <= KnowledgeSourceApproval.MaximumTitleCharacters)
        {
            return heading;
        }

        var cut = heading.LastIndexOf(' ', KnowledgeSourceApproval.MaximumTitleCharacters - 1);
        return cut > 0 ? heading[..cut] : heading[..KnowledgeSourceApproval.MaximumTitleCharacters];
    }

    /// <summary>
    /// Splits one section at paragraph boundaries while it can, and inside a paragraph only at a space,
    /// so that no passage ends mid-word and no character is ever broken in half.
    /// </summary>
    private static IReadOnlyList<string> Split(string text)
    {
        var limit = KnowledgeSourceApproval.MaximumSourceBytes;
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var paragraph in text.Split(ParagraphBreak))
        {
            foreach (var piece in Pieces(paragraph, limit))
            {
                var separator = current.Length == 0 ? "" : ParagraphBreak;
                if (Bytes(current.Length == 0 ? piece : current + separator + piece) > limit)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                    separator = "";
                }

                current.Append(separator).Append(piece);
            }
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return parts.Count > 0 ? parts : throw new DomainException(ErrorCode.InvalidInput);
    }

    /// <summary>One paragraph, cut into pieces that each fit, at spaces wherever possible.</summary>
    private static IReadOnlyList<string> Pieces(string paragraph, int limit)
    {
        if (Bytes(paragraph) <= limit)
        {
            return [paragraph];
        }

        var pieces = new List<string>();
        var remaining = paragraph;
        while (Bytes(remaining) > limit)
        {
            var length = Math.Min(remaining.Length, limit);
            while (length > 1 && Bytes(remaining[..length]) > limit)
            {
                length--;
            }

            var cut = remaining.LastIndexOf(' ', length - 1);
            if (cut <= 0)
            {
                // No space to cut at: keep the characters whole and never split a surrogate pair.
                cut = char.IsHighSurrogate(remaining[length - 1]) ? length - 1 : length;
            }

            pieces.Add(remaining[..cut].TrimEnd());
            remaining = remaining[cut..].TrimStart();
        }

        if (remaining.Length > 0)
        {
            pieces.Add(remaining);
        }

        return pieces;
    }

    private static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);
}
