using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

/// <summary>Exact owner acknowledgement of the container-only browser sandbox and current source/provenance.
/// This request supplies no executable code, runtime settings, or runner result.</summary>
public sealed record StartSourceSmokeRequest(string? ScopeSha256, string? ReviewBindingSha256, bool AcceptContainerOnlyBrowserSandbox);

public static class SourceSmokeConsent
{
    public static void Require(StartSourceSmokeRequest request, StaticWebVerificationScopePreview scope)
    {
        if (!request.AcceptContainerOnlyBrowserSandbox)
        {
            throw new DomainException(ErrorCode.SmokeIsolationAckRequired);
        }

        if (scope.Status != "SCOPE_CANDIDATE" || scope.ExecutionEnabled ||
            scope.VerificationStatus != "GENERATED_NOT_TESTED" || scope.Blockers.Count != 0 ||
            !Sha256Hex.IsValid(scope.ScopeSha256) || !Sha256Hex.IsValid(scope.LineageSha256) ||
            !Sha256Hex.IsValid(scope.SourceFingerprint) || !Sha256Hex.IsValid(scope.ReviewBindingSha256) ||
            request.ScopeSha256 != scope.ScopeSha256 || request.ReviewBindingSha256 != scope.ReviewBindingSha256)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }
    }

    /// <summary>Consent is necessary but not sufficient. The runtime and adapter gates remain closed.</summary>
    public static void RequireClosed(StartSourceSmokeRequest request, StaticWebVerificationScopePreview scope)
    {
        Require(request, scope);
        throw new DomainException(ErrorCode.ExecutionUnavailable);
    }
}
