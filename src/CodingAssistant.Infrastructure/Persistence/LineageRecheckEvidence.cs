using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal static class LineageRecheckEvidence
{
    internal static async Task<IReadOnlyList<RepairRecheckFindingView>> BuildAsync(AppDbContext db, Job job,
        RepairRecheckWork work, IReadOnlyList<LineageRecheckSubmission> submissions, CancellationToken cancellation)
    {
        var results = new List<RepairRecheckFindingView>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var finding in work.Findings)
        {
            var gate = RepairRecheckGate.Evaluate(finding.Finding, work.Child.Sources, work.Binding.AuthorizedPaths);
            var verdict = gate == RepairRecheckGate.OutOfScope ? "NotChecked" : "NotAddressed";
            LineageRecheckReceipt? receipt = null;
            if (gate == RepairRecheckGate.Passed)
            {
                var matching = submissions.Where(s => s.ReviewId == finding.ReviewId && s.FindingIndex == finding.FindingIndex &&
                    s.Path == finding.Finding.Path).ToArray();
                if (matching.Length != 1)
                {
                    throw new DomainException(ErrorCode.ModelOutputRejected);
                }

                var submission = matching[0];
                var reply = submission.Reply;
                if (!used.Add(reply.LeaseId) || reply.ResponseSha256 != Sha256Hex.Of(reply.Text).Value)
                {
                    throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
                }

                var draft = LineageRecheckProtocol.Parse(reply.Text);
                verdict = draft.Verdict;
                var reference = LineageRecheckProtocol.ReferenceFor(job.Id, work.Binding, work.Child.SourceFingerprint(),
                    work.LineageSha256!, finding);
                receipt = new(submission.Model, reply.ModelDigest, reply.LeaseId, reply.ResponseSha256, draft.Rationale,
                    LineageRecheckProtocol.Digest(reference, verdict, draft.Rationale));
                await RequireLeaseAsync(db, job, work.Child.SourceFingerprint(), finding, reference, verdict, receipt, cancellation);
            }

            results.Add(new(finding.ReviewId, finding.FindingIndex, finding.Finding.Origin, finding.Finding.Path, gate, verdict, "Open", receipt));
        }

        if (used.Count != submissions.Count)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        return results;
    }

    internal static async Task ValidateStoredAsync(AppDbContext db, Job job, RepairCycleBinding binding,
        IReadOnlyList<EngineeringSourceFile> files, RepairProposal proposal, IReadOnlyList<RepairRecheckFindingView> verdicts,
        CancellationToken cancellation)
    {
        var payload = JsonSerializer.Deserialize<RepairRecheckJob>(job.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new DomainException(ErrorCode.SourceChanged);
        var source = SourceFingerprints.OfAny(files);
        if (payload.ChildSourceSha256 != source || !Sha256Hex.IsValid(payload.ChildLineageSha256) || job.Attempt != 1)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var findings = proposal.Snapshot().Findings;
        if (verdicts.Count != findings.Count || verdicts.Select(v => (v.ReviewId, v.Path, v.FindingIndex, v.Origin)).Distinct().Count() != verdicts.Count)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in findings)
        {
            var finding = new RepairRecheckFinding(f.Reference.ReviewId, f.Reference.FindingIndex, f.Finding);
            var view = verdicts.SingleOrDefault(v => v.ReviewId == finding.ReviewId && v.Path == f.Reference.Path &&
                v.FindingIndex == finding.FindingIndex && v.Origin == finding.Finding.Origin)
                ?? throw new DomainException(ErrorCode.SourceChanged);
            var gate = RepairRecheckGate.Evaluate(f.Finding, files, binding.AuthorizedPaths);
            if (view.Gate != gate || view.State != "Open")
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (gate == RepairRecheckGate.Passed)
            {
                var receipt = view.Receipt ?? throw new DomainException(ErrorCode.SourceChanged);
                if (!used.Add(receipt.LeaseId))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                var reference = LineageRecheckProtocol.ReferenceFor(job.Id, binding, source, payload.ChildLineageSha256!, finding);
                await RequireLeaseAsync(db, job, source, finding, reference, view.Verdict, receipt, cancellation);
            }
            else if (view.Receipt is not null || view.Verdict != (gate == RepairRecheckGate.OutOfScope ? "NotChecked" : "NotAddressed"))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
    }

    private static async Task RequireLeaseAsync(AppDbContext db, Job job, string source, RepairRecheckFinding finding,
        string reference, string verdict, LineageRecheckReceipt receipt, CancellationToken cancellation)
    {
        var role = Enum.Parse<AgentRole>(finding.Finding.Origin);
        if (verdict is not ("Addressed" or "NotAddressed" or "UnableToDetermine") ||
            !LineageRecheckProtocol.ValidRationale(receipt.Rationale) ||
            receipt.ProposalSha256 != LineageRecheckProtocol.Digest(reference, verdict, receipt.Rationale) ||
            !ModelName.IsValidLocal(receipt.Model) || !Sha256Hex.IsValid(receipt.ModelDigest) ||
            !Sha256Hex.IsValid(receipt.ResponseSha256) || !HexId.IsValid(receipt.LeaseId) ||
            !await db.InferenceLeases.AnyAsync(l => l.ProjectId == job.ProjectId && l.Id == receipt.LeaseId &&
                l.ReferenceId == reference && l.Role == role && l.SourceSha256 == source &&
                l.Model == receipt.Model && l.ModelDigest == receipt.ModelDigest && l.ResponseSha256 == receipt.ResponseSha256 &&
                l.State == InferenceLeaseState.ResponseAccepted && l.StartedUtc >= job.CreatedUtc, cancellation))
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }
}
