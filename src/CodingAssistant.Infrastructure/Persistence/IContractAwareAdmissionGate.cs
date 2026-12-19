using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner-local qualification-only boundary. No production registration or HTTP input.
/// A gate must re-read the exact durable claim and reservation, independently validate
/// the live approved plan and preceding scenario, and irreversibly consume the host slot
/// before the engineering transaction commits. Any failure is terminal for that slot.
/// </summary>
internal interface IContractAwareAdmissionGate
{
    Task RequireAndConsumeAsync(AppDbContext context, EngineeringRunState state, BoundedGenerationAdmission grant,
        CancellationToken cancellation);

    Task RequireAndConsumeJobAsync(AppDbContext context, EngineeringRunState state, BoundedGenerationAdmission grant,
        JobId jobId, CancellationToken cancellation);
}
