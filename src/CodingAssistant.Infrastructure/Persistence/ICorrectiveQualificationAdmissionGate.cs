using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Additional owner-local boundary for the fresh D11 profile only. No normal host registration.
/// The existing lineage store must still prove the exact authority and independently rechecked
/// parent; this gate consumes a separate fixed-cohort slot before admission can commit.
/// </summary>
internal interface ICorrectiveQualificationAdmissionGate : IContractAwareAdmissionGate
{
    Task RequireAndConsumeRepairAsync(AppDbContext context, EngineeringRunState parent,
        LineageRepairAuthorization authority, RepairCycleBinding binding, JobId jobId, CancellationToken cancellation);

    Task RequireCurrentRepairAsync(AppDbContext context, EngineeringRunState child,
        RepairCycleBinding binding, JobId jobId, CancellationToken cancellation);
}
