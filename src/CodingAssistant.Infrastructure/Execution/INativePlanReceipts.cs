using CodingAssistant.Domain.Execution;
using CodingAssistant.Infrastructure.Persistence;

namespace CodingAssistant.Infrastructure.Execution;

// Delivery evidence shows the saved native plan as history. Only the pilot knows how to prove that a
// successor plan still has its original receipts, so the product asks through this one check.
internal interface INativePlanReceipts
{
    /// <summary>Throws when the saved review is not backed by its exact original records.</summary>
    Task RequireAsync(AppDbContext context, NativeEvaluationReview review, NativeEvaluationIdentity current,
        CancellationToken cancellation);
}
