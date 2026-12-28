namespace CodingAssistant.Domain.Knowledge;

/// <summary>
/// The languages a documentation profile may serve. Persisted by ordinal inside hashed snapshot
/// metadata: append new members at the end, never reorder or remove one.
/// </summary>
public enum DocumentationLanguage
{
    Python,
    CSharp,
    JavaScript,
    Rust,
    TypeScript,
}

/// <summary>
/// How much authority a source carries, strongest first. Persisted by ordinal: append only.
/// A packet keeps the distinction; a weaker source is never silently dropped or promoted.
/// </summary>
public enum DocumentationAuthority
{
    /// <summary>Normative language specifications and official references.</summary>
    NormativeReference,

    /// <summary>Official tutorials and explanatory guides.</summary>
    OfficialGuide,

    /// <summary>Official ecosystem documentation: packaging, environments, tooling.</summary>
    OfficialEcosystem,

    /// <summary>A third-party source the owner approved by name.</summary>
    ApprovedThirdParty,

    /// <summary>General web content. Never a source for an engineering decision, and never fetched.</summary>
    UntrustedWeb,
}

/// <summary>Whether a source describes released behaviour or unreleased behaviour.</summary>
public enum DocumentationStability
{
    /// <summary>Released and stable: stable Rust, a shipped language version, a final specification.</summary>
    Stable,

    /// <summary>Nightly, preview, unstable or proposal material, which must be labelled as such.</summary>
    Unstable,
}

/// <summary>Where the exact text of a snapshot came from on the attempt that produced it.</summary>
public enum DocumentationCacheStatus
{
    /// <summary>Read from the network on this attempt.</summary>
    Fetched,

    /// <summary>Served from a snapshot that was already held, with no network access.</summary>
    Cached,
}

/// <summary>
/// The authority order as a rule rather than a convention. <see cref="DocumentationAuthority.UntrustedWeb"/>
/// exists in the model only so that it can be refused; nothing admits it.
/// </summary>
public static class DocumentationTrust
{
    /// <summary>True when a source of this authority may be fetched, stored or retrieved at all.</summary>
    public static bool IsAdmissible(DocumentationAuthority authority) =>
        Enum.IsDefined(authority) && authority != DocumentationAuthority.UntrustedWeb;

    /// <summary>The authority, or a refusal. Used wherever an authority arrives from outside.</summary>
    public static DocumentationAuthority Require(DocumentationAuthority authority) =>
        IsAdmissible(authority) ? authority : throw new DomainException(ErrorCode.InvalidProfile);

    /// <summary>Lower ranks stronger. For ordering a packet, never for hiding the weaker source.</summary>
    public static int Rank(DocumentationAuthority authority) => (int)Require(authority);

    /// <summary>The stronger of two admissible authorities.</summary>
    public static DocumentationAuthority Stronger(DocumentationAuthority left, DocumentationAuthority right) =>
        Rank(left) <= Rank(right) ? Require(left) : Require(right);

    /// <summary>
    /// True when two sources that disagree must both be reported with their authority, which is
    /// whenever they do not carry the same authority. Equal authority is an unresolved conflict.
    /// </summary>
    public static bool Disagreement(DocumentationAuthority left, DocumentationAuthority right) =>
        Rank(left) != Rank(right);
}
