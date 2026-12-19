namespace CodingAssistant.Application.Agents;

/// <summary>Host-selected input categories and source excerpt decisions; never message or file content.</summary>
public sealed record AgentContextManifest(string PlanSha256, string SpecificationSha256, string ArchitectureSha256,
    bool LaunchPreparation, int PerFileLimit, int TotalBudget, IReadOnlyList<string> Categories,
    IReadOnlyList<AgentSourceExcerpt> SourceFiles);

/// <summary>One prior-file entry in the actual serialization order. Hash identifies the saved file, not the excerpt.</summary>
public sealed record AgentSourceExcerpt(string Sha256, int OriginalCharacters, int IncludedCharacters, string Reason);
