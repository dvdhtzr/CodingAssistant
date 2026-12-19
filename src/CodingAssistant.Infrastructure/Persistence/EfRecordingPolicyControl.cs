using System.Security.Cryptography;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Isolated qualification composition only. Never generates a key on a consent request.
/// Revocation remains possible when the protected key is absent or unreadable.</summary>
internal sealed class EfRecordingPolicyControl(EfObservatoryCaptureStore store, WindowsObservatoryKeyStore keys)
    : IRecordingPolicyControl
{
    public async Task<RecordingPolicy> ChangeAsync(ProjectId project, long expectedRevision, RecordingLevel level,
        string confirmation, Func<bool> stillAuthorized, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !stillAuthorized())
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (level != RecordingLevel.Operational)
        {
            // Reject stale/incorrect consent before touching the key.
            var current = await store.ReadPolicyAsync(project, cancellation);
            _ = current.Change(expectedRevision, level, confirmation, true);
            var key = keys.Open();
            CryptographicOperations.ZeroMemory(key);
        }

        return await store.ChangePolicyAsync(project, expectedRevision, level, confirmation, true,
            cancellation, stillAuthorized);
    }
}
