using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// The owner's documentation curation. Reading is an act of theirs: no assignment, plan, run or agent
/// reaches any of this. Approving a passage goes through the same source approval as everything else.
/// </summary>
internal static class DocumentationEndpoints
{
    /// <param name="Urls">The addresses the owner gave. Nothing here finds an address.</param>
    public sealed record ReadRequest(string ProfileId, string Version, IReadOnlyList<string> Urls);

    /// <param name="Purposes">Role purposes by name, such as <c>Implementation</c>. An unknown one is refused.</param>
    public sealed record StagedApprovalRequest(IReadOnlyList<string> Purposes, string Model,
        string? ModelDigest, string? Confirmation);

    /// <param name="Purpose">The role purpose by name, such as <c>Implementation</c>.</param>
    /// <param name="Limit">How many sources at most, up to what one selection may put behind a purpose.</param>
    public sealed record SelectionRequest(string Language, string Version, string Purpose, int Limit = 4);

    public sealed record ProfileView(string ProfileId, int ProfileVersion, string ProfileSha256, string RegistrySha256,
        string Language, string? Framework, string? FrameworkVersion, string Authority, string Host,
        IReadOnlyList<string> PathPrefixes, string MinimumVersion, string? MaximumVersion, string License,
        int MaximumPagesPerFetch);

    internal static void MapDocumentationEndpoints(this RouteGroupBuilder group)
    {
        var documentation = group.MapGroup("/documentation");

        documentation.MapGet("/profiles", (string projectId, string? language) =>
            Results.Ok(DocumentationSourceRegistry.All
                .Where(profile => language is null ||
                    string.Equals(profile.Language.ToString(), language, StringComparison.OrdinalIgnoreCase))
                .Select(View).ToArray()))
            .WithName("V9DocumentationProfiles").Produces<ProfileView[]>();

        documentation.MapGet("/staged", async (string projectId, DocumentationCurationService curation,
            CancellationToken cancellation) =>
            Results.Ok(await curation.ListAsync(ProjectId.Parse(projectId), cancellation)))
            .WithName("V9DocumentationStaged").Produces<StagedDocumentationList>();

        // Selection decides which approved documentation grounds one purpose, and records the decision,
        // including when nothing was selected. It reaches no host and approves nothing.
        documentation.MapPost("/selection", async (string projectId, SelectionRequest request,
            DocumentationSelectionService selection, CancellationToken cancellation) =>
            Results.Ok(await selection.SelectAsync(ProjectId.Parse(projectId), Language(request.Language),
                request.Version, Purpose(request.Purpose), request.Limit, cancellation)))
            .WithName("V9DocumentationSelection").Produces<DocumentationSelectionView>();

        // The one call in the product that reaches a host. It answers DOCUMENTATION_FETCH_DISABLED
        // until the owner has enabled fetching, which is their act and not this endpoint's.
        documentation.MapPost("/read", async (string projectId, ReadRequest request,
            DocumentationCurationService curation, CancellationToken cancellation) =>
            Results.Ok(await curation.ReadAsync(ProjectId.Parse(projectId), request.ProfileId, request.Version,
                request.Urls ?? [], cancellation)))
            .WithName("V9DocumentationRead").Produces<DocumentationReadResult>();

        documentation.MapPost("/staged/{id}/preview", async (string projectId, string id,
            StagedApprovalRequest request, DocumentationCurationService curation, IModelCatalog models,
            CancellationToken cancellation) =>
        {
            var digest = await RequireInstalledAsync(models, request.Model, cancellation);
            return Results.Ok(new KnowledgeEndpoints.SourcePreview(await curation.PreviewAsync(
                ProjectId.Parse(projectId), id, Purposes(request.Purposes), request.Model, digest, cancellation),
                digest));
        })
            .WithName("V9DocumentationStagedPreview").Produces<KnowledgeEndpoints.SourcePreview>();

        documentation.MapPost("/staged/{id}/approve", async (string projectId, string id,
            StagedApprovalRequest request, DocumentationCurationService curation, IModelCatalog models,
            CancellationToken cancellation) =>
        {
            var digest = await RequireInstalledAsync(models, request.Model, cancellation);
            if (digest != request.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            return Results.Ok(await curation.ApproveAsync(ProjectId.Parse(projectId), id, Purposes(request.Purposes),
                request.Model, digest, request.Confirmation, cancellation));
        })
            .WithName("V9DocumentationStagedApprove").Produces<KnowledgeSourceSummary>();

        documentation.MapDelete("/staged/{id}", async (string projectId, string id,
            DocumentationCurationService curation, CancellationToken cancellation) =>
            await curation.DiscardAsync(ProjectId.Parse(projectId), id, cancellation)
                ? Results.NoContent()
                : throw new DomainException(ErrorCode.NotFound))
            .WithName("V9DocumentationDiscardStaged").Produces(StatusCodes.Status204NoContent);
    }

    /// <summary>
    /// The owner's chosen purposes, by name, in the order the curation record requires. A name that is
    /// not one of the six is refused rather than ignored.
    /// </summary>
    private static IReadOnlyList<KnowledgePurpose> Purposes(IReadOnlyList<string>? names)
    {
        if (names is null || names.Count is 0 or > 6)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var purposes = new List<KnowledgePurpose>();
        foreach (var name in names)
        {
            if (!Enum.TryParse<KnowledgePurpose>(name, ignoreCase: false, out var purpose) ||
                !Enum.IsDefined(purpose) || purposes.Contains(purpose))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            purposes.Add(purpose);
        }

        purposes.Sort();
        return purposes;
    }

    /// <summary>One of the languages the registry knows, by name. An unknown one is refused.</summary>
    private static DocumentationLanguage Language(string? name) =>
        Enum.TryParse<DocumentationLanguage>(name, ignoreCase: false, out var language) && Enum.IsDefined(language)
            ? language
            : throw new DomainException(ErrorCode.InvalidInput);

    /// <summary>One purpose, by name, for a selection. The plural form above is for an approval.</summary>
    private static KnowledgePurpose Purpose(string? name) =>
        Enum.TryParse<KnowledgePurpose>(name, ignoreCase: false, out var purpose) && Enum.IsDefined(purpose)
            ? purpose
            : throw new DomainException(ErrorCode.InvalidInput);

    private static ProfileView View(DocumentationProfile profile) => new(profile.ProfileId, profile.ProfileVersion,
        profile.Digest(), DocumentationSourceRegistry.Digest(), profile.Language.ToString(),
        profile.Framework?.ToString(), profile.FrameworkVersion, profile.Authority.ToString(), profile.Host,
        profile.PathPrefixes, profile.MinimumVersion, profile.MaximumVersion, profile.License,
        profile.MaximumPagesPerFetch);

    /// <summary>The same check the other approval path makes: an exact, installed, local model.</summary>
    private static async Task<string> RequireInstalledAsync(IModelCatalog models, string model,
        CancellationToken cancellation)
    {
        _ = ModelName.Require(model);
        var digest = await models.DigestAsync(model, cancellation);
        return Sha256Hex.IsValid(digest) ? digest! : throw new DomainException(ErrorCode.LocalModelUnavailable);
    }
}
