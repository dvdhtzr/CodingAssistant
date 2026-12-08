using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Application.Review;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string RetainedProposalId = "a9c5224a5254322ae1a9cf68faa4e310";
    private const string RetainedProposalHash = "918794462b9d4596040df3b4da49d3ed6b985bbc74702ad64ba852eb7587a1e8";
    private const string RetainedReviewId = "861e670e7ca376506f127151a9cf936b";
    private const string RetainedParentSource = "7c8e96d09b559044a0c03b8c326677c74373e1c029c20d35a83f7ab18eb72a81";
    private const string RetainedParentLineage = "4a339a8c399987d2999400b09652c5728ac36d0b8dcab3898cbbc053920569ba";

    private sealed record RetainedTriageItem(string IssueId, string Path, int Index, string Classification, string Rationale);

    private static object PreviewRetainedTriage(RepairProposalView proposal, CandidateScopeRejection target,
        string commit, string coder, string coderDigest, string reviewer, string reviewerDigest)
    {
        Assert.Equal(RetainedProposalId, proposal.Id);
        Assert.Equal(RetainedProposalHash, proposal.ProposalSha256);
        Assert.Equal(RetainedReviewId, proposal.Snapshot.ReviewId);
        Assert.Equal(RetainedParentSource, target.SourceFingerprint);
        Assert.Equal(RetainedParentLineage, target.Scope.LineageSha256);
        Assert.Equal(RetainedParentSource, proposal.Snapshot.SourceSha256);
        Assert.Equal(RetainedParentLineage, proposal.Snapshot.LineageSha256);
        Assert.Equal(0, proposal.Revision);
        Assert.Equal(Sha256Hex.Of("[]").Value, proposal.TriageSha256);
        Assert.Empty(proposal.Decisions);
        Assert.Equal(9, proposal.Snapshot.Findings.Count);
        var js = Assert.Single(target.SourceFiles, file => file.Path == "app.js");
        var html = Assert.Single(target.SourceFiles, file => file.Path == "index.html");
        Assert.Equal("de76b4d780fe86246ff73263e5dd86fc92a9a8bd1e0220ae6c6c31d78f2e3c18", js.Sha256);
        Assert.Equal("0c7c3ead62eaf4dc70b842c9fcb0792c1a8a2880a427acce443622dc5c50f877", html.Sha256);
        Assert.Contains("// Existing arithmetic logic remains unchanged", js.Content, StringComparison.Ordinal);
        Assert.Contains("// Existing logic for other buttons", js.Content, StringComparison.Ordinal);
        Assert.Contains("// Existing keyboard handling logic remains unchanged", js.Content, StringComparison.Ordinal);
        Assert.Contains("src=\"app.js\" defer", html.Content, StringComparison.Ordinal);
        Assert.Contains("href=\"styles.css\"", html.Content, StringComparison.Ordinal);
        Assert.Contains("style=\"display: none;\"", html.Content, StringComparison.Ordinal);

        var rows = proposal.Snapshot.Findings.Select(f =>
        {
            var reference = f.Reference;
            Assert.Equal(RetainedReviewId, reference.ReviewId);
            Assert.True(reference.Current && reference.LatestReview);
            var file = Assert.Single(target.SourceFiles, source => source.Path == reference.Path);
            Assert.Equal(file.Sha256, reference.FileSha256);
            Assert.NotNull(f.Finding.SourceExcerpt);
            Assert.Contains(f.Finding.SourceExcerpt!, file.Content, StringComparison.Ordinal);
            var (classification, rationale) = (reference.Path, reference.FindingIndex) switch
            {
                ("app.js", 0) => ("NeedsVerification", "Generic button selection is not itself a security defect; test actual accessible controls and their actions."),
                ("app.js", 1) => ("ImplementationDefect", "The retained script substitutes a comment for arithmetic implementation; implement all original arithmetic criteria and preserve history."),
                ("app.js", 2) => ("NeedsVerification", "The exact retained HTML defers app.js; the claimed early DOM access is not established. Verify startup independently."),
                ("app.js", 3) => ("NeedsVerification", "The current button IDs support the stated extraction; behavior still requires checking, not a mandated ID convention."),
                ("app.js", 4) => ("ImplementationDefect", "The button branch is a placeholder and keyboard handling is absent; complete shared input logic, recall and persistence to satisfy the unchanged specification."),
                ("app.js", 5) => ("NeedsVerification", "Deferred loading defeats the asserted timing defect; verify history on reload and restart independently."),
                ("index.html", 0) => ("ImplementationDefect", "The relative styles.css asset is absent from the exact saved file set; remove the dangling reference without adding a file."),
                ("index.html", 1) => ("NeedsVerification", "Global keyboard input does not require a focused input element. Implement keyboard handling in the script and verify the original criteria."),
                ("index.html", 2) => ("ImplementationDefect", "The inline style violates the approved restricted markup contract. Correct markup including native output, history section and accessible Back recall while preserving controls."),
                _ => throw new InvalidOperationException("Unexpected retained finding identity."),
            };
            return new RetainedTriageItem(f.IssueId, reference.Path, reference.FindingIndex, classification, rationale);
        }).ToArray();
        Assert.Equal(9, rows.Select(row => (row.Path, row.Index)).Distinct().Count());
        string[] paths = ["app.js", "index.html"];
        Assert.Equal(paths, rows.Where(row => row.Classification == "ImplementationDefect")
            .Select(row => row.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var binding = new
        {
            version = "retained-two-file-repair-authorization-v1",
            commit,
            projectId = RetainedRepairProject,
            parentRunId = RetainedRepairRun,
            parentSourceSha256 = RetainedParentSource,
            parentLineageSha256 = RetainedParentLineage,
            proposalId = proposal.Id,
            proposalSha256 = proposal.ProposalSha256,
            triageSha256 = proposal.TriageSha256,
            triageRevision = proposal.Revision,
            planSha256 = proposal.Snapshot.PlanSha256,
            coder,
            coderDigest,
            reviewer,
            reviewerDigest,
            paths,
            decisions = rows,
            maximumRepairAdmissions = 1,
            maximumRecheckAdmissions = 1,
            executionEnabled = false,
        };
        var hash = CanonicalJson.Hash(binding).Value;
        return new { Binding = binding, BindingSha256 = hash, Confirmation = "AUTHORIZE RETAINED TWO-FILE REPAIR " + hash };
    }
}
