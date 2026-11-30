namespace CodingAssistant.Api;

// An operation identifies the response contract, independently of the model's role
// or transport purpose. Add identifiers only when a contract is migrated.
internal enum MafResponseOperation
{
    IndependentFindingRecheck,
    IndependentLeadFileReview,
    IndependentQaFileReview,
    TechnicalLeadCoordination,
    RootCauseInvestigation,
    RootCauseIndependentReview,
    SoftwareEngineerGeneration,
    SoftwareEngineerRepair,
    TechnicalLeadImplementationPlan,
    SolutionArchitectRecommendation,
    ProductOwnerInterview,
    ProductOwnerSpecification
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
    internal int Attempt { get; init; }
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
        CancellationToken token,Func<string?,bool>? handleIntermediate=null,
        Func<string?,bool>? classifyIntermediate=null,
        Func<MafResponseRejection,StoreFailure>? exhaustedFailure=null,
        bool parserOnlyRetry=false,Action? beforeAttempt=null)
    {
        if(maximumAttempts<1)throw new ArgumentOutOfRangeException(nameof(maximumAttempts));
        for(var attempt=1;;)
        {
            token.ThrowIfCancellationRequested();
            // Durable host admission runs before inference, outside the response retry catch.
            beforeAttempt?.Invoke();
            var context=new MafResponseAttemptContext { Attempt=attempt };
            var phase=MafResponsePhase.Provider;
            var retryableOutput=true;
            try
            {
                var raw=await invoke(token);
                token.ThrowIfCancellationRequested();
                // Intermediate responses are admitted by the caller and have
                // their own bounded budget. Host inspection/processing failures
                // are never treated as malformed output.
                // Some contracts retry malformed request envelopes, but never
                // retry failures from the host that handles an admitted request.
                if(classifyIntermediate is not null)phase=MafResponsePhase.Parser;
                if(handleIntermediate is not null &&
                    (classifyIntermediate is null || classifyIntermediate(raw)))
                {
                    retryableOutput=false;
                    if(handleIntermediate(raw))continue;
                    retryableOutput=true;
                }
                phase=MafResponsePhase.Parser;
                return parse(raw,context);
            }
            catch(StoreFailure error) when(retryableOutput && (!parserOnlyRetry || phase==MafResponsePhase.Parser) && canRetry(error.Code))
            {
                var rejection=new MafResponseRejection(operation,phase,attempt,
                    maximumAttempts,error.Code,context.Category,context.EvidenceLine);
                onRejected(rejection);
                token.ThrowIfCancellationRequested();
                if(attempt>=maximumAttempts)
                {
                    if(exhaustedFailure is not null)throw exhaustedFailure(rejection);
                    throw;
                }
                prepareRetry(rejection);
                attempt++;
            }
        }
    }
}
