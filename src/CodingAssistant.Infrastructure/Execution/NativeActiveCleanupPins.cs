using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Additional owner-supplied pin for the fixed cleanup-only bridge.
/// Shares the exact immutable observer closure and binaries; never selects a different observer.</summary>
internal sealed class NativeActiveCleanupPins
{
    private readonly string _activeBridgeSha256;

    private NativeActiveCleanupPins(NativeCleanupObservationPins observer, string activeBridgeSha256)
    {
        Observer = observer;
        _activeBridgeSha256 = activeBridgeSha256;
        BindingSha256 = CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            kind = "active-native-cleanup-only-pins",
            observerBindingSha256 = observer.BindingSha256,
            activeBridgeSha256,
        }).Value;
    }

    internal NativeCleanupObservationPins Observer { get; }
    internal string Script => Observer.ActiveRecoveryScript;
    internal string BindingSha256 { get; }

    internal static NativeActiveCleanupPins Prepare(NativeCleanupObservationPins observer, string activeBridgeSha256)
    {
        var pins = new NativeActiveCleanupPins(observer, activeBridgeSha256);
        pins.VerifyFiles();
        return pins;
    }

    internal void VerifyFiles()
    {
        Observer.VerifyFiles();
        EvaluationBinderPins.RequireFile(Script, _activeBridgeSha256);
    }
}
