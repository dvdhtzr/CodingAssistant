namespace CodingAssistant.Api;

// An operation identifies the response contract, independently of the model's role
// or transport purpose. Add identifiers only when a contract is migrated.
internal enum MafResponseOperation
{
    IndependentFindingRecheck
}

internal enum MafResponsePhase
{
    Provider,
    Parser
}

// Metadata only. No raw response, prompt, source text or exception message.
internal sealed record MafResponseRejection(MafResponseOperation Operation,
    MafResponsePhase Phase,int Attempt,int MaximumAttempts,string Code,string Category,
    int? EvidenceLine);

internal sealed class MafResponseAttemptContext
{
    internal string Category { get; private set; } = "PROVIDER_RESPONSE";
    internal int? EvidenceLine { get; private set; }
    internal void SetCategory(string category) => Category=category;
    internal void SetEvidenceLine(int line) => EvidenceLine=line;
}

// Only invocation and parsing belong inside the retry boundary. The caller
// owns domain admission, tools, persistence and authorization. Feedback and
// diagnostics callbacks run outside that boundary; their failures are not
// treated as rejected model responses.
internal static class MafResponseRunner
{
    internal static async Task<T> RunAsync<T>(
        MafResponseOperation operation,int maximumAttempts,
        Func<CancellationToken,Task<string?>> invoke,
        Func<string?,MafResponseAttemptContext,T> parse,
        Func<string,bool> canRetry,
        Action<MafResponseRejection> onRejected,
        Action<MafResponseRejection> prepareRetry,
        CancellationToken token)
    {
        if(maximumAttempts<1)throw new ArgumentOutOfRangeException(nameof(maximumAttempts));
        for(var attempt=1;;attempt++)
        {
            token.ThrowIfCancellationRequested();
            var context=new MafResponseAttemptContext();
            var phase=MafResponsePhase.Provider;
            try
            {
                var raw=await invoke(token);
                token.ThrowIfCancellationRequested();
                phase=MafResponsePhase.Parser;
                return parse(raw,context);
            }
            catch(StoreFailure error) when(canRetry(error.Code))
            {
                var rejection=new MafResponseRejection(operation,phase,attempt,
                    maximumAttempts,error.Code,context.Category,context.EvidenceLine);
                onRejected(rejection);
                token.ThrowIfCancellationRequested();
                if(attempt>=maximumAttempts)throw;
                prepareRetry(rejection);
            }
        }
    }
}
