using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

/// <summary>Existing ordinary recheck reference grammar, shared by invocation and optional evidence validation.</summary>
public static class OrdinaryRecheckReference
{
    public static string For(string childRunId, JobId recheck, string origin, string path, int groupCount) =>
        EngineeringRunState.ReferenceFor(childRunId, "recheck:" + recheck.Value + ":" + origin +
            (groupCount == 1 ? "" : ":" + Sha256Hex.Of(path).Value));
}
