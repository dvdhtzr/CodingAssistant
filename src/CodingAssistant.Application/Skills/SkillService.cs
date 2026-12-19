using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Skills;

namespace CodingAssistant.Application.Skills;

public sealed record SkillReviewRequest(int SchemaVersion, int ExpectedRevision, string? ReviewSha256, string? Decision,
    string? Confirmation, bool LocalUsePermissionConfirmed);

/// <summary>An owner's request to use an approved skill for one model call.</summary>
public sealed record SkillUseRequest(string? Name, int ReviewRevision, string? ReviewSha256, string? RequestId);

public enum SkillReviewStatus
{
    NotReviewed,
    StaleReview,
    ApprovedLocalReviewNotActive,
    Revoked,
}

public sealed record ProjectSkillReview(SkillCatalogEntry Skill, string ReviewSha256, int Revision,
    SkillReviewStatus Status, bool ApprovedForLocalInstructionReview, IReadOnlyList<SkillReviewEvent> History);

/// <summary>An admitted use: the instructions to give the model, and the receipt to finish afterwards.</summary>
public sealed record AdmittedSkill(SkillUse Use, string Instructions);

/// <summary>Owner of the <c>skill_reviews</c> and <c>skill_uses</c> tables.</summary>
public interface ISkillStore
{
    Task<IReadOnlyList<SkillReviewEvent>> ReviewsAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>Appends a review; returns false if another review took the same revision first.</summary>
    Task<bool> TryAddReviewAsync(SkillReviewEvent review, CancellationToken cancellation);

    Task<IReadOnlyList<SkillUse>> UsesAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>Records an admitted use; returns false if the request ID was already used.</summary>
    Task<bool> TryAdmitAsync(SkillUse use, CancellationToken cancellation);

    Task FinishAsync(SkillUse use, CancellationToken cancellation);
}

/// <summary>
/// Project-scoped owner review of catalog skills, and admission of approved skills into model calls
/// (ported from v1 <c>SkillReviewStore</c> and <c>ProductOwnerSkillUse</c>). A review is not
/// activation, execution approval or a redistribution licence.
/// </summary>
public sealed class SkillService(IProjectStore projects, ISkillStore store, TimeProvider clock)
{
    public const int SchemaVersion = 1;

    public static string ReviewSha256(ProjectId projectId, SkillCatalogEntry skill) =>
        CanonicalJson.Hash(new
        {
            schemaVersion = SchemaVersion,
            projectId = projectId.Value,
            skill.Name,
            skill.Version,
            skill.SourceUrl,
            skill.SourceCommit,
            skill.ContentSha256,
            skill.License,
            skill.Compatibility,
            role = skill.Role.ToString(),
            skill.Scope,
            skill.MaximumBytes,
            skill.RequiredToolCategories,
            policy = "local-instruction-review-only",
        }).Value;

    public async Task<IReadOnlyList<ProjectSkillReview>> ReviewsAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await RequireProjectAsync(projectId, cancellation);
        var history = await store.ReviewsAsync(projectId, cancellation);
        return [.. SkillCatalog.All.Select(skill => View(projectId, skill, history))];
    }

    public async Task<ProjectSkillReview> ReviewAsync(ProjectId projectId, string name, SkillReviewRequest request,
        CancellationToken cancellation)
    {
        if (request.SchemaVersion != SchemaVersion || request.ExpectedRevision < 0 || request.ReviewSha256 is null)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var decision = request.Decision switch
        {
            "ApproveLocalUse" => SkillReviewDecision.ApproveLocalUse,
            "Revoke" => SkillReviewDecision.Revoke,
            _ => throw new DomainException(ErrorCode.InvalidInput),
        };
        var skill = SkillCatalog.Find(name);
        await RequireProjectAsync(projectId, cancellation);
        var before = View(projectId, skill, await store.ReviewsAsync(projectId, cancellation));
        if (request.ExpectedRevision != before.Revision || request.ReviewSha256 != before.ReviewSha256)
        {
            throw new DomainException(ErrorCode.StaleSkillReview);
        }

        var approve = decision == SkillReviewDecision.ApproveLocalUse;
        var phrase = (approve ? "APPROVE LOCAL USE " : "REVOKE ") + before.ReviewSha256;
        if (request.Confirmation != phrase || request.LocalUsePermissionConfirmed != approve)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (approve == before.ApprovedForLocalInstructionReview)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var review = SkillReviewEvent.Record(projectId, skill.Name, before.Revision + 1, skill.Role, skill.Version,
            skill.ContentSha256, skill.License, before.ReviewSha256, decision, clock.GetUtcNow());
        if (!await store.TryAddReviewAsync(review, cancellation))
        {
            throw new DomainException(ErrorCode.StaleSkillReview);
        }

        return View(projectId, skill, await store.ReviewsAsync(projectId, cancellation));
    }

    public async Task<IReadOnlyList<SkillUse>> UsesAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await RequireProjectAsync(projectId, cancellation);
        return await store.UsesAsync(projectId, cancellation);
    }

    /// <summary>
    /// Admits an approved skill for one call by <paramref name="role"/>. The use is bound to the exact
    /// current review, the operation, a hash of the exact context and the model.
    /// </summary>
    public async Task<AdmittedSkill> AdmitAsync(ProjectId projectId, SkillUseRequest request, AgentRole role,
        string operation, Sha256Hex context, string model, CancellationToken cancellation)
    {
        var skill = SkillCatalog.All.SingleOrDefault(s => s.Name == request.Name && s.Role == role)
            ?? throw new DomainException(ErrorCode.SkillScopeDenied);
        if (!HexId.IsValid(request.RequestId) || request.ReviewRevision < 1 || !Sha256Hex.IsValid(request.ReviewSha256) ||
            skill.RequiredToolCategories.Count != 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var review = View(projectId, skill, await store.ReviewsAsync(projectId, cancellation));
        if (!review.ApprovedForLocalInstructionReview || review.Revision != request.ReviewRevision ||
            review.ReviewSha256 != request.ReviewSha256)
        {
            throw new DomainException(ErrorCode.StaleSkillReview);
        }

        if ((await store.UsesAsync(projectId, cancellation)).Count >= SkillUse.MaxUsesPerProject)
        {
            throw new DomainException(ErrorCode.SkillUseLimit);
        }

        var use = SkillUse.Admit(projectId, request.RequestId!, skill.Name, role, review.Revision, review.ReviewSha256,
            skill.ContentSha256, operation, context, model, clock.GetUtcNow());
        return await store.TryAdmitAsync(use, cancellation)
            ? new AdmittedSkill(use, SkillCatalog.InstructionContext(skill))
            : throw new DomainException(ErrorCode.IdempotencyConflict);
    }

    public async Task FinishAsync(AdmittedSkill admitted, bool returned)
    {
        admitted.Use.Finish(returned, clock.GetUtcNow());
        await store.FinishAsync(admitted.Use, CancellationToken.None);
    }

    /// <summary>
    /// Runs <paramref name="call"/> with the named skill's instructions when one is requested, or with
    /// null otherwise. The use is admitted before the call and finished afterwards, either way.
    /// </summary>
    public async Task<T> RunAsync<T>(ProjectId projectId, SkillUseRequest? request, string skillName, AgentRole role,
        string operation, Func<Sha256Hex> context, string model, Func<string?, Task<T>> call, CancellationToken cancellation)
    {
        if (request is null)
        {
            return await call(null);
        }

        if (request.Name != skillName)
        {
            throw new DomainException(ErrorCode.SkillScopeDenied);
        }

        var admitted = await AdmitAsync(projectId, request, role, operation, context(), model, cancellation);
        try
        {
            var result = await call(admitted.Instructions);
            await FinishAsync(admitted, returned: true);
            return result;
        }
        catch
        {
            await FinishAsync(admitted, returned: false);
            throw;
        }
    }

    private static ProjectSkillReview View(ProjectId projectId, SkillCatalogEntry skill,
        IReadOnlyList<SkillReviewEvent> allHistory)
    {
        var hash = ReviewSha256(projectId, skill);
        var history = allHistory.Where(e => e.SkillName == skill.Name).OrderBy(e => e.Revision).ToList();
        var latest = history.LastOrDefault();
        var current = latest is not null && latest.ReviewSha256 == hash && latest.Role == skill.Role &&
            latest.Version == skill.Version && latest.ContentSha256 == skill.ContentSha256 && latest.License == skill.License;
        var approved = current && latest!.Decision == SkillReviewDecision.ApproveLocalUse && latest.LocalUseConfirmed;
        var status = latest is null ? SkillReviewStatus.NotReviewed
            : !current ? SkillReviewStatus.StaleReview
            : approved ? SkillReviewStatus.ApprovedLocalReviewNotActive
            : latest.Decision == SkillReviewDecision.Revoke ? SkillReviewStatus.Revoked
            : SkillReviewStatus.NotReviewed;
        return new ProjectSkillReview(skill, hash, latest?.Revision ?? 0, status, approved, history);
    }

    private async Task RequireProjectAsync(ProjectId projectId, CancellationToken cancellation)
    {
        if (await projects.FindAsync(projectId, cancellation) is null)
        {
            throw new DomainException(ErrorCode.NotFound);
        }
    }
}
