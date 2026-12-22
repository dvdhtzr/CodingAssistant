using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Immutable, versioned mapping approvals. Only exact complete case matches can be approved.
/// Activity holds identifiers and hashes, never prose, evaluator code or model output.
/// Current readback reconstructs the original mapping against the current approved plan and exact source.</summary>
internal sealed class EfBehavioralMappingStore(IDbContextFactory<AppDbContext> contexts, IBehavioralContractInspector inspector,
    IBehavioralAssertionProjector projector, IBehavioralDriverEvidenceSource drivers, TimeProvider clock) : IBehavioralMappingStore
{
    private const string Version = "behavioral-mapping-v1";
    private const string ReferenceType = "BehavioralMappingApproval";
    private const string Approved = "BehavioralMappingApproved";
    private const string Matched = "BehavioralMappingCriterionBound";
    private const string Revoked = "BehavioralMappingRevoked";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Revocation(string ApprovalSha256);

    public async Task<BehavioralMappingProposal> PrepareAsync(ProjectId project, BehavioralCoveragePreviewRequest proposal,
        CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        var initial = await CapturePreviewAsync(db, project, proposal, cancellation);
        RequireMatched(initial);
        using var driver = await drivers.CaptureAsync(db, initial.Projection.EvaluatorSha256, cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        db.ChangeTracker.Clear();
        var current = Build(await CapturePreviewAsync(db, project, proposal, cancellation), driver.Binding);
        driver.RequireFor(db);
        await transaction.CommitAsync(cancellation);
        return current;
    }

    public async Task<BehavioralMappingApprovalView> ApproveAsync(ProjectId project, BehavioralMappingApprovalRequest request,
        CancellationToken cancellation)
    {
        var proposal = request.Proposal ?? throw new DomainException(ErrorCode.InvalidInput);
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        var initial = await CapturePreviewAsync(db, project, proposal, cancellation);
        RequireMatched(initial);
        using var driver = await drivers.CaptureAsync(db, initial.Projection.EvaluatorSha256, cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        db.ChangeTracker.Clear();
        var current = Build(await CapturePreviewAsync(db, project, proposal, cancellation), driver.Binding);
        var id = current.ApprovalSha256;
        if (request.Confirmation != current.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var saved = await ReadAsync(db, project, id, cancellation);
        if (saved is null)
        {
            if (await db.ActivityEvents.CountAsync(e => e.ProjectId == project && e.Kind == Approved &&
                e.ReferenceType == ReferenceType, cancellation) >= 100)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            var now = clock.GetUtcNow();
            Add(db, project, id, Approved, current.Binding.SourceSha256, current.Binding, now);
            foreach (var criterion in current.Criteria)
            {
                Add(db, project, id, Matched, current.Binding.SourceSha256, criterion, now);
            }

            await db.SaveChangesAsync(cancellation);
            saved = new BehavioralMappingApprovalView(id, current.Binding, current.Criteria, now, "Approved", true, current.Preview);
        }
        else
        {
            if (saved.State == "Revoked" || !Same(saved, current))
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            saved = saved with { Current = true, Preview = current.Preview };
        }

        driver.RequireFor(db);
        await transaction.CommitAsync(cancellation);
        return saved;
    }

    public async Task<BehavioralMappingApprovalView> GetAsync(ProjectId project, string id, CancellationToken cancellation)
    {
        _ = Sha256Hex.Parse(id);
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        var historical = await ReadAsync(db, project, id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (historical.State == "Revoked")
        {
            return historical;
        }

        try
        {
            using var driver = await drivers.CaptureAsync(db, historical.Binding.Driver.EvaluatorSha256, cancellation);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
            db.ChangeTracker.Clear();
            var saved = await ReadAsync(db, project, id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            if (saved.State == "Revoked")
            {
                await transaction.CommitAsync(cancellation);
                return saved;
            }

            var current = await ReconstructAsync(db, project, saved, driver.Binding, inspector, projector, cancellation);
            driver.RequireFor(db);
            await transaction.CommitAsync(cancellation);
            return saved with { Current = true, Preview = current.Preview };
        }
        catch (DomainException)
        {
            return historical with { State = "NotCurrent" };
        }
    }

    public async Task<BehavioralMappingApprovalView> RevokeAsync(ProjectId project, string id, string? confirmation,
        CancellationToken cancellation)
    {
        _ = Sha256Hex.Parse(id);
        if (confirmation != "REVOKE COVERAGE MAPPING " + id)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var saved = await ReadAsync(db, project, id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (saved.State != "Revoked")
        {
            Add(db, project, id, Revoked, saved.Binding.SourceSha256, new Revocation(id), clock.GetUtcNow());
            await db.SaveChangesAsync(cancellation);
        }

        await transaction.CommitAsync(cancellation);
        return saved with { State = "Revoked", Current = false, Preview = null };
    }

    internal static async Task<BehavioralMappingApprovalView> RequireCurrentAsync(AppDbContext db, ProjectId project,
        string id, BehavioralDriverBinding driver, IBehavioralContractInspector inspector,
        IBehavioralAssertionProjector projector, CancellationToken cancellation)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var saved = await ReadAsync(db, project, id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (saved.State != "Approved")
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var current = await ReconstructAsync(db, project, saved, driver, inspector, projector, cancellation);
        return saved with { Current = true, Preview = current.Preview };
    }

    private static async Task<BehavioralMappingProposal> ReconstructAsync(AppDbContext db, ProjectId project,
        BehavioralMappingApprovalView saved, BehavioralDriverBinding driver, IBehavioralContractInspector inspector,
        IBehavioralAssertionProjector projector, CancellationToken cancellation)
    {
        var binding = saved.Binding;
        var review = new BehavioralReviewRequest(binding.RunId, binding.SourceSha256, binding.LineageSha256,
            saved.Criteria.Select(c => new BehavioralMapping(c.CriterionId, c.Cases)).ToArray());
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, binding.RunId, cancellation);
        var input = inspector.Capture(source, review);
        var projection = projector.Project(input.EvaluatorSource);
        var obligations = saved.Criteria.Select(c => new BehavioralCriterionObligations(c.CriterionId,
            c.Cases.Select(name => new BehavioralCaseObligations(name,
                projection.Cases.Single(item => item.Name == name).Steps.Select(step => step.Operation).ToArray())).ToArray())).ToArray();
        var current = Build(BehavioralCoveragePreviewService.Capture(project, source, new(review, obligations), inspector, projector), driver);
        if (!Same(saved, current))
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        return current;
    }

    private async Task<BehavioralCoveragePreview> CapturePreviewAsync(AppDbContext db, ProjectId project,
        BehavioralCoveragePreviewRequest proposal, CancellationToken cancellation)
    {
        var run = HexId.Require(proposal.Review?.RunId);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, run, cancellation);
        return BehavioralCoveragePreviewService.Capture(project, source, proposal, inspector, projector);
    }

    private static void RequireMatched(BehavioralCoveragePreview preview)
    {
        if (!preview.StaticSequencesMatch)
        {
            throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
        }
    }

    private static BehavioralMappingProposal Build(BehavioralCoveragePreview preview, BehavioralDriverBinding driver)
    {
        RequireMatched(preview);
        if (driver.Version != "trusted-calculation-driver-binding-v1" || driver.EvaluatorSha256 != preview.Projection.EvaluatorSha256 ||
            !Sha256Hex.IsValid(driver.EvidenceSha256) || driver.Capabilities.Count != 2 ||
            !driver.Capabilities.ToHashSet(StringComparer.Ordinal).SetEquals(["FreshIsolatedSession", "NewBrowserProcessSamePrivateProfile"]) ||
            preview.Criteria.SelectMany(c => c.Cases).SelectMany(c => c.DriverRequirements)
                .Any(requirement => !driver.Capabilities.Contains(requirement, StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        var receipts = preview.Criteria.Select(c => new BehavioralMappingCriterionReceipt(c.CriterionId,
            Sha256Hex.Of(c.CriterionText).Value, c.Cases.Select(item => item.CaseName).ToArray(), CanonicalJson.Hash(c).Value))
            .OrderBy(c => c.CriterionId, StringComparer.Ordinal).ToArray();
        var binding = new BehavioralMappingBinding(Version, preview.ProjectId, preview.RunId, preview.SourceSha256,
            preview.LineageSha256, preview.PlanSha256, preview.SpecificationSha256, preview.ArchitectureSha256,
            preview.PreviewSha256, preview.Projection.ProjectionSha256, preview.ContractSha256, driver,
            CanonicalJson.Hash(receipts).Value, receipts.Length);
        return new(binding, preview, receipts);
    }

    private static bool Same(BehavioralMappingApprovalView saved, BehavioralMappingProposal current) =>
        saved.Id == current.ApprovalSha256 && CanonicalJson.Hash(saved.Criteria) == CanonicalJson.Hash(current.Criteria);

    private static void Add<T>(AppDbContext db, ProjectId project, string id, string kind, string source, T payload, DateTimeOffset now) =>
        ActivityLog.Append(db, ActivityEvent.Create(project, kind, now, new ActivityDetails(ActivityActor.HumanOwner,
            ReferenceType: ReferenceType, ReferenceId: id, SourceSha256: source, PayloadJson: JsonSerializer.Serialize(payload, Json))));

    internal static async Task<BehavioralMappingApprovalView?> ReadAsync(AppDbContext db, ProjectId project, string id,
        CancellationToken cancellation)
    {
        var rows = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project && e.ReferenceType == ReferenceType &&
            e.ReferenceId == id).OrderBy(e => e.Sequence).Take(67).ToListAsync(cancellation);
        if (rows.Count == 0)
        {
            return null;
        }

        try
        {
            var header = rows[0];
            var binding = Read<BehavioralMappingBinding>(header);
            if (header.Kind != Approved || binding.Version != Version || binding.ProjectId != project.Value ||
                CanonicalJson.Hash(binding).Value != id || binding.CriterionCount is < 1 or > 64 ||
                rows.Any(row => row.Actor != ActivityActor.HumanOwner || row.Origin != ActivityOrigin.HostObservation ||
                    row.SourceSha256 != binding.SourceSha256 || row.Model is not null))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var receipts = rows.Where(r => r.Kind == Matched).Select(Read<BehavioralMappingCriterionReceipt>)
                .OrderBy(c => c.CriterionId, StringComparer.Ordinal).ToArray();
            var revocations = rows.Where(r => r.Kind == Revoked).ToArray();
            if (receipts.Length != binding.CriterionCount || receipts.Select(c => c.CriterionId).Distinct(StringComparer.Ordinal).Count() != receipts.Length ||
                CanonicalJson.Hash(receipts).Value != binding.CriteriaSha256 || rows.Count != 1 + receipts.Length + revocations.Length ||
                revocations.Length > 1 || (revocations.Length == 1 &&
                    (rows[^1].Kind != Revoked || Read<Revocation>(revocations[0]).ApprovalSha256 != id)))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return new(id, binding, receipts, header.CreatedUtc, revocations.Length == 0 ? "Approved" : "Revoked", false, null);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    private static T Read<T>(ActivityEvent row) where T : class =>
        JsonSerializer.Deserialize<T>(row.PayloadJson, Json) ?? throw new DomainException(ErrorCode.SourceChanged);
}
