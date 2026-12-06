using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal static class DelegatedTriageEvidence
{
    internal sealed record Captured(DelegatedTriageBinding Binding, RepairProposal Proposal, EngineeringRunState Source,
        string EvidenceJson);

    internal static async Task<Captured> CaptureAsync(AppDbContext db, CollaborationSession session, string requestId,
        string proposalId, string path, int index, CancellationToken cancellation)
    {
        var project = session.ProjectId;
        var proposal = await EfRepairProposalStore.FindAsync(db, project, proposalId, cancellation);
        await EfRepairProposalStore.RequireCurrentProposalAsync(db, proposal, cancellation);
        var snapshot = proposal.Snapshot();
        if (!await db.Jobs.AnyAsync(j => j.Id == proposal.ReviewId && j.ProjectId == project && j.State == JobState.Succeeded,
            cancellation))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, session.RunId, cancellation);
        var state = source.State;
        var policy = await EfDelegationStore.LoadAsync(db, project, cancellation);
        var current = CollaborationBinding.Capture(state, source.LineageSha256, source.LatestSource, policy);
        var binding = DelegatedTriageBinding.Capture(requestId, session, current, policy, state, proposal, path, index);
        var finding = snapshot.Findings.Single(f => f.IssueId == binding.IssueId && f.Reference == binding.Finding);
        var file = state.Sources.Single(f => f.Path == path && f.Sha256 == finding.Reference.FileSha256);
        var task = state.Planning.RequireCurrentApprovedPlan().Outline.Tasks.SingleOrDefault(t => t.Id == file.LastWorkItemId);
        var excerpt = finding.Finding.SourceExcerpt;
        var position = string.IsNullOrEmpty(excerpt) ? -1 : file.Content.IndexOf(excerpt, StringComparison.Ordinal);
        var start = Math.Max(0, position - 1500);
        var length = Math.Min(4000, file.Content.Length - start);
        var evidence = JsonSerializer.Serialize(new
        {
            finding,
            approvedTask = task,
            sourceContext = new
            {
                file.Path,
                file.Sha256,
                file.LastWorkItemId,
                start,
                text = file.Content.Substring(start, length),
                literalExcerptPresent = position >= 0,
                truncated = length != file.Content.Length,
            },
            relatedFiles = state.Sources.OrderBy(f => f.Path, StringComparer.Ordinal)
                .Select(f => new { f.Path, f.Sha256, f.LastWorkItemId }),
            verification = "GENERATED_NOT_TESTED",
            investigation = "Only static evidence. No executed checks or established root cause.",
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (evidence.Length > 24000)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return new(binding, proposal, state, evidence);
    }
}
