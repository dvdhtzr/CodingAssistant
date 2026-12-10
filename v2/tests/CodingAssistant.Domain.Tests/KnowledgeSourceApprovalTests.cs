using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class KnowledgeSourceApprovalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static KnowledgeSourceDraft Draft() => new(ProjectId.New(), HexId.New(), 0, null,
        "Architecture constraints", "Use the existing application database.", "nomic-embed-text:v1.5",
        Sha256Hex.Of("model").Value);

    [Fact]
    public void Exact_confirmation_binds_source_project_model_title_and_version()
    {
        var draft = Draft();
        var preview = KnowledgeSourceApproval.Preview(draft);
        Assert.Equal(preview, KnowledgeSourceApproval.Preview(draft));
        foreach (var altered in new[]
        {
            draft with { ProjectId = ProjectId.New() },
            draft with { SourceId = HexId.New() },
            draft with { Title = "Other title" },
            draft with { Text = draft.Text + "!" },
            draft with { Model = "another-model" },
            draft with { ModelDigest = Sha256Hex.Of("other").Value },
            draft with { ExpectedVersion = 1, PreviousApprovalSha256 = preview.ApprovalSha256 },
        })
        {
            Assert.Equal(ErrorCode.ApprovalMismatch, Assert.Throws<DomainException>(() =>
                KnowledgeSourceVersion.Approve(altered, preview.Confirmation, Now)).Error);
        }

        var source = KnowledgeSourceVersion.Approve(draft, preview.Confirmation, Now);
        source.RequireCurrent(preview.ApprovalSha256);
        Assert.True(source.IsAuthorized);
    }

    [Fact]
    public void Revocation_and_supersession_do_not_revive_old_approval()
    {
        var draft = Draft();
        var first = KnowledgeSourceVersion.Approve(draft, KnowledgeSourceApproval.Preview(draft).Confirmation, Now);
        var successorDraft = draft with
        {
            ExpectedVersion = first.Version,
            PreviousApprovalSha256 = first.ApprovalSha256,
            Text = "New constraint",
        };
        var second = KnowledgeSourceVersion.Approve(successorDraft,
            KnowledgeSourceApproval.Preview(successorDraft).Confirmation, Now);
        first.Supersede(second, Now);
        Assert.Throws<DomainException>(() => first.RequireCurrent(first.ApprovalSha256));
        Assert.Throws<DomainException>(() => second.Revoke("wrong", Now));
        second.Revoke(KnowledgeSourceApproval.RevocationConfirmation(second.ProjectId, second.SourceId,
            second.Version, second.ApprovalSha256), Now);
        Assert.Throws<DomainException>(() => second.RequireCurrent(second.ApprovalSha256));
        Assert.Equal(draft.Text, first.Text);
    }

    [Fact]
    public void Source_size_is_bounded_in_utf8_not_just_characters()
    {
        var draft = Draft() with { Text = new string('é', 4097) };
        Assert.Throws<DomainException>(() => KnowledgeSourceApproval.Preview(draft));
    }
}
