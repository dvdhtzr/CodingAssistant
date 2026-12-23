using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Engineering;

/// <summary>
/// Everything the Software Engineer receives for one owner-authorized repair. Findings are literal static findings
/// and the existing files are the exact inherited source; all of it is untrusted data for the model.
/// </summary>
public sealed record SoftwareRepairRequest(
    ProjectId ProjectId,
    string Model,
    string Objective,
    string ApprovedSpecification,
    ImplementationPlan Plan,
    ArchitectureBinding Architecture,
    IReadOnlyList<EngineeringSourceFile> ExistingFiles,
    IReadOnlyList<string> AuthorizedPaths,
    IReadOnlyList<EngineeringFinding> Findings,
    string ReferenceId)
{
    public Func<CancellationToken, Task>? RequireCurrentAsync { get; init; }
    public string? ExpectedModelDigest { get; init; }
    public string[]? StagedPaths { get; init; }

    /// <summary>What the host saw when the version to repair was tested in Docker, if it was.</summary>
    public string? WebTestResults { get; init; }
}

/// <summary>
/// The Software Engineer repairing one authorized scope (implemented in the Agents project). Source text only; the
/// host re-validates every replacement against the exact authorization before it can be saved.
/// </summary>
public interface ISoftwareRepairer
{
    Task<EngineeringResult> RepairAsync(SoftwareRepairRequest request, CancellationToken cancellation);
}
