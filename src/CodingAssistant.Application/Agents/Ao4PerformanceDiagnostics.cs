using System.Diagnostics;

namespace CodingAssistant.Application.Agents;

/// <summary>Metadata-only timing scopes for AO4 corrective diagnostics. No listener is installed by
/// the production host. Scope names are fixed by callers; no project, model, payload or artifact data.</summary>
public static class Ao4PerformanceDiagnostics
{
    public const string SourceName = "CodingAssistant.AO4.Performance";
    private static readonly ActivitySource Source = new(SourceName);

    public static System.Diagnostics.Activity? Start(string operation) => Source.StartActivity(operation);
}
