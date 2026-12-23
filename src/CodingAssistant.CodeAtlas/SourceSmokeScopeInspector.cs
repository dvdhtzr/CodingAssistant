using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.CodeAtlas;

public sealed class SourceSmokeScopeInspector : ISourceSmokeScopeInspector
{
    public SourceSmokeScopeBinding? Inspect(VerificationSource source) => Bind(source, StaticWebVerificationScope.Preview(source));

    public SourceSmokeScopeBinding? InspectForWebTests(VerificationSource source) =>
        Bind(source, StaticWebVerificationScope.Preview(source, eitherChoice: true));

    private static SourceSmokeScopeBinding? Bind(VerificationSource source, StaticWebVerificationScopePreview scope)
    {
        return scope is
        {
            Status: "SCOPE_CANDIDATE",
            ExecutionEnabled: false,
            VerificationStatus: "GENERATED_NOT_TESTED",
            ScopeSha256: not null,
            SourceFingerprint: not null,
            LineageSha256: not null,
            ReviewBindingSha256: not null
        } &&
            scope.Blockers.Count == 0
            ? new SourceSmokeScopeBinding(source.State.Run.ProjectId, scope.EngineeringRunId, scope.PlanSha256,
                scope.SourceFingerprint, scope.ScopeSha256, scope.LineageSha256, scope.ReviewBindingSha256, scope.Files.Count)
            : null;
    }
}
