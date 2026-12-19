using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Planning;

/// <summary>One alternative the Solution Architect (or owner) proposes for a topic.</summary>
public sealed record ArchitectureOption(string Id, string Label, string Benefit, string Tradeoff, string? RuntimeProfileId);

public enum ArchitectureDecisionStatus
{
    Proposed,
    Approved,
    Deferred,
    Superseded,
}

/// <summary>
/// One revision of a technical decision for a topic (v1 <c>architecture_decisions</c>). Revisions are
/// append-only; a new proposal supersedes the previous one. The owner approves (choosing one option)
/// or defers, using the exact proposal hash. Approval is planning only, never execution consent.
/// </summary>
public sealed partial class ArchitectureDecision
{
    public const int SchemaVersion = 1;

    /// <summary>The two decisions every project needs before planning.</summary>
    public static readonly IReadOnlyList<string> Topics = ["technology-stack", "architecture-style"];

    public static readonly StateMachine<ArchitectureDecisionStatus> Transitions = new([
        (ArchitectureDecisionStatus.Proposed, ArchitectureDecisionStatus.Approved),
        (ArchitectureDecisionStatus.Proposed, ArchitectureDecisionStatus.Deferred),
        (ArchitectureDecisionStatus.Proposed, ArchitectureDecisionStatus.Superseded),
        (ArchitectureDecisionStatus.Approved, ArchitectureDecisionStatus.Superseded),
        (ArchitectureDecisionStatus.Deferred, ArchitectureDecisionStatus.Superseded),
    ]);

    // For EF Core materialization only.
    private ArchitectureDecision()
    {
        Topic = SpecificationSha256 = RecommendedOptionId = Rationale = OptionsJson = ProposalSha256 = "";
    }

    public ProjectId ProjectId { get; private set; }

    public string Topic { get; private set; }

    public int Revision { get; private set; }

    public int SpecificationVersion { get; private set; }

    public string SpecificationSha256 { get; private set; }

    public string RecommendedOptionId { get; private set; }

    public string Rationale { get; private set; }

    public string OptionsJson { get; private set; }

    public string ProposalSha256 { get; private set; }

    public ArchitectureDecisionStatus Status { get; private set; }

    public string? SelectedOptionId { get; private set; }

    public DateTimeOffset ProposedUtc { get; private set; }

    public DateTimeOffset? ReviewedUtc { get; private set; }

    public IReadOnlyList<ArchitectureOption> Options =>
        JsonSerializer.Deserialize<List<ArchitectureOption>>(OptionsJson) ?? [];

    public ArchitectureOption? SelectedOption => Options.SingleOrDefault(o => o.Id == SelectedOptionId);

    /// <summary>A topic the Solution Architect may be asked about.</summary>
    public static bool IsTopic(string? topic) => topic is not null && Topics.Contains(topic);

    /// <summary>Owner proposals and history accept any well-formed topic id (v1 behaviour).</summary>
    public static bool IsTopicId(string? topic) => topic is not null && IdPattern().IsMatch(topic);

    /// <summary>Validates a proposal's content (v1 rules). Throws <paramref name="error"/> when invalid.</summary>
    public static (string Recommended, string Rationale, IReadOnlyList<ArchitectureOption> Options) ValidateProposal(
        string? recommendedOptionId, string? rationale, IReadOnlyList<ArchitectureOption>? options, ErrorCode error)
    {
        if (options is null || options.Count is < 2 or > 6)
        {
            throw new DomainException(error);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var clean = new List<ArchitectureOption>();
        foreach (var option in options)
        {
            if (option is null || !ids.Add(ValidId(option.Id, error)))
            {
                throw new DomainException(error);
            }

            if (option.RuntimeProfileId is not null && RuntimeProfiles.Find(option.RuntimeProfileId) is null)
            {
                throw new DomainException(error == ErrorCode.InvalidInput ? ErrorCode.InvalidProfile : error);
            }

            clean.Add(new ArchitectureOption(option.Id, ValidText(option.Label, 100, error), ValidText(option.Benefit, 500, error),
                ValidText(option.Tradeoff, 500, error), option.RuntimeProfileId));
        }

        var recommended = ValidId(recommendedOptionId, error);
        return ids.Contains(recommended)
            ? (recommended, ValidText(rationale, 2000, error), clean)
            : throw new DomainException(error);
    }

    internal static ArchitectureDecision Propose(ProjectId projectId, string topic, int revision, int specificationVersion,
        string specificationSha256, string recommended, string rationale, IReadOnlyList<ArchitectureOption> options,
        DateTimeOffset now)
    {
        var hash = CanonicalJson.Hash(new
        {
            schemaVersion = SchemaVersion,
            projectId = projectId.Value,
            topic,
            revision,
            specificationVersion,
            specificationSha256,
            recommendedOptionId = recommended,
            rationale,
            options,
        });
        return new ArchitectureDecision
        {
            ProjectId = projectId,
            Topic = topic,
            Revision = revision,
            SpecificationVersion = specificationVersion,
            SpecificationSha256 = specificationSha256,
            RecommendedOptionId = recommended,
            Rationale = rationale,
            OptionsJson = JsonSerializer.Serialize(options),
            ProposalSha256 = hash.Value,
            Status = ArchitectureDecisionStatus.Proposed,
            ProposedUtc = now,
        };
    }

    /// <summary>Approves (with one of its options) or defers this proposal. The caller has checked the confirmation.</summary>
    internal void Review(bool approve, string? selectedOptionId, DateTimeOffset now)
    {
        if (approve ? !Options.Any(o => o.Id == selectedOptionId) : selectedOptionId is not null)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        Status = Transitions.Move(Status, approve ? ArchitectureDecisionStatus.Approved : ArchitectureDecisionStatus.Deferred);
        SelectedOptionId = selectedOptionId;
        ReviewedUtc = now;
    }

    internal void Supersede() => Status = Transitions.Move(Status, ArchitectureDecisionStatus.Superseded);

    private static string ValidId(string? id, ErrorCode error) =>
        id is not null && IdPattern().IsMatch(id) ? id : throw new DomainException(error);

    private static string ValidText(string? value, int max, ErrorCode error)
    {
        var text = value?.Trim();
        return text is { Length: >= 2 } && text.Length <= max &&
            !text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))
            ? text
            : throw new DomainException(error);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,47}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
