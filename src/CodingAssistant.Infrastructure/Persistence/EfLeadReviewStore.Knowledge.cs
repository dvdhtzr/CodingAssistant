using System.Text.Json;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfLeadReviewStore : IReviewKnowledgeStore
{
    public Task<LeadReviewBinding> PreviewAsync(ProjectId projectId, string runId, string sourceSha256,
        string model, string modelDigest, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var source = await CaptureAsync(context, projectId, HexId.Require(runId), cancellation);
            var binding = Binding(source, model, modelDigest);
            if (binding.SourceSha256 != sourceSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return binding;
        }, cancellation);

    public Task<LeadReviewRun> AdmitAsync(ProjectId projectId, LeadReviewBinding expected, AgentRole role,
        KnowledgeJobGrant grant, string? confirmation, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var source = await CaptureAsync(context, projectId, HexId.Require(expected.RunId), cancellation);
            var current = Binding(source, expected.Model, expected.ModelDigest);
            if (current != expected)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            grant.RequireBinding(projectId, role, current.Digest(role), current.Model, current.ModelDigest, confirmation);
            var review = await AddReviewAsync(context, projectId, current with { KnowledgeGrant = grant }, role,
                now, cancellation);
            var job = context.Jobs.Local.Single(j => j.Id == review.Id);
            await EfKnowledgeJobAdmission.AddAsync(context, job, review.RunId, grant, confirmation, now, cancellation);
            await context.SaveChangesAsync(cancellation);
            return review;
        }, cancellation);

    /// <summary>Readback of historical accepted review metadata. Revoking a source blocks future retrieval,
    /// not the immutable record of a review which already committed against current authority.</summary>
    private static async Task RequireHistoricalKnowledgeAsync(AppDbContext context, LeadReviewRun review,
        EngineeringRunState source, AgentRole role, KnowledgeJobGrant grant, ISourceReviewFile report,
        CancellationToken cancellation)
    {
        var file = source.Sources.SingleOrDefault(f => f.Path == report.Path && f.Sha256 == report.SourceSha256)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        var work = KnowledgeJobWorkIdentity.ReviewFile(grant, review, source, file, historical: true);
        var reference = LeadReviewHandler.ReferenceFor(review.Id, report.Path, role);
        var actor = ActivityActors.From(role);
        var type = SourceReviewRoles.Prefix(role) + "Review";
        var leaseMarker = "\"LeaseId\":\"" + report.LeaseId + "\"";
        var rows = await context.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == review.ProjectId &&
            e.Kind == "RoleKnowledgeContextUsed" && e.ReferenceType == type && e.ReferenceId == review.ReportsSha256 &&
            e.Actor == actor && e.Origin == ActivityOrigin.HostObservation && e.Model == review.Model &&
            e.PayloadJson.Contains(leaseMarker)).Take(2).ToListAsync(cancellation);
        if (rows.Count != 1 || !Sha256Hex.IsValid(rows[0].SourceSha256))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        try
        {
            using var json = JsonDocument.Parse(rows[0].PayloadJson);
            var root = json.RootElement;
            if (root.GetProperty("Purpose").GetInt32() != (int)grant.Purpose ||
                root.GetProperty("WorkSha256").GetString() != work ||
                root.GetProperty("ReferenceId").GetString() != reference ||
                root.GetProperty("CanonicalSourceSha256").GetString() != review.SourceSha256 ||
                root.GetProperty("QuerySha256").GetString() != Sha256Hex.Of(grant.Query).Value ||
                !HexId.IsValid(root.GetProperty("QueryLeaseId").GetString()) ||
                root.GetProperty("LeaseId").GetString() != report.LeaseId ||
                root.GetProperty("ResponseSha256").GetString() != report.ResponseSha256 ||
                root.GetProperty("ModelDigest").GetString() != review.ModelDigest ||
                root.GetProperty("count").GetInt32() is < 1 or > 2)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var receipt = new KnowledgeInferenceReceipt(role, reference, review.SourceSha256, rows[0].SourceSha256!,
                review.ModelDigest).Payload();
            if (!await context.ActivityEvents.AnyAsync(e => e.ProjectId == review.ProjectId &&
                e.Kind == "OllamaResponseAccepted" && e.ReferenceType == "OllamaRequest" && e.ReferenceId == report.LeaseId &&
                e.Actor == actor && e.Origin == ActivityOrigin.HostObservation && e.SourceSha256 == review.SourceSha256 &&
                e.Model == review.Model && e.PayloadJson == receipt, cancellation))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}
