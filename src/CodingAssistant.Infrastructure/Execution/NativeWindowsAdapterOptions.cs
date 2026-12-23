namespace CodingAssistant.Infrastructure.Execution;

/// <summary>
/// Pinned identities for the Windows-native qualification adapter.
/// This contract is intentionally side-by-side with the retired container
/// contract until the native evaluator and evidence migration are complete.
/// It does not enable execution by itself.
/// </summary>
public sealed class NativeWindowsAdapterOptions
{
    public string WorkerExecutableSha256 { get; init; } = "";
    public string EvaluatorExecutableSha256 { get; init; } = "";
    public string WorkerModuleClosureSha256 { get; init; } = "";
    public string EvaluatorModuleClosureSha256 { get; init; } = "";
    public string FixtureSha256 { get; init; } = "";
    public string SourceSha256 { get; init; } = "";
    public string PolicySha256 { get; init; } = "";
    public string JobAdapterSha256 { get; init; } = "";

    public bool IsComplete() =>
        IsSha256(WorkerExecutableSha256) &&
        IsSha256(EvaluatorExecutableSha256) &&
        IsSha256(WorkerModuleClosureSha256) &&
        IsSha256(EvaluatorModuleClosureSha256) &&
        IsSha256(FixtureSha256) &&
        IsSha256(SourceSha256) &&
        IsSha256(PolicySha256) &&
        IsSha256(JobAdapterSha256);

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
}
