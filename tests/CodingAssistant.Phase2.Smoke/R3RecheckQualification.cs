using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Api;
using Microsoft.Extensions.AI;

// A qualification-only caller of the production verifier; no application host,
// database admission, configured-role mutation, generated-source execution or receipts.
internal static partial class R3RecheckQualification
{
    private const string Operation="IndependentFindingRecheck";
    private const string Stamp="2026-12-01T00:00:00Z";
    private const string Requirement="For every integer age, eligibility is true exactly when age is at least 18.";
    private const string Original="function isEligible(age) {\n    return age >= 16;\n}";
    private sealed record Fixture(string Id,IssueVerificationInput Input,string ExpectedOutcome,
        int ExpectedLine,string RequiredEvidence);
    private sealed record Attempt(int Number,string Status,string? Phase=null,string? Code=null,string? Category=null);
    private sealed record Trial(string FixtureId,string FixtureSha256,int TrialNumber,
        string? DigestBefore,string? DigestAfter,bool ProvenanceMatched,
        bool ContractAccepted,bool OutcomeCorrect,bool GroundedEvidence,bool DiagnosticEvidence,bool OracleCorrect,
        string? Outcome,string? Evidence,string? Rationale,string? Failure,
        bool Cancelled,bool TimedOut,int ClientCalls,long ElapsedMs,IReadOnlyList<Attempt> Attempts,IReadOnlyList<LocalMafTransportObservation> Transport);

    private static string Hash(string value)=>Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string FixtureHash(Fixture fixture)=>Hash(JsonSerializer.Serialize(fixture));

    private static Fixture MakeFixture(string role,bool resolved)
    {
        const string task="11111111111111111111111111111111";
        const string originalRun="22222222222222222222222222222222";
        const string candidateRun="33333333333333333333333333333333";
        const string work="eligibility";
        const string path="eligibility.js";
        var specSha=Hash(Requirement);
        var architecture=new DraftArchitectureContract(1,1,specSha,
            [new("technology-stack",1,Hash("javascript"),"javascript","Plain JavaScript",
                "Simple pure function","No browser behavior is assessed",null),
             new("architecture-style",1,Hash("pure-function"),"pure-function","Pure function",
                "Single deterministic comparison","No input coercion assessment",null)],Hash("fixture-architecture-v1"));
        var outline=new ImplementationOutline("Implement the eligibility rule.",
            [new(work,"Eligibility rule",Requirement,[],[Requirement])],
            ["Inspect the comparison against the integer age requirement."],[]);
        // Fixed synthetic identities, not actual approved database records.
        var plan=new ImplementationPlan(task,1,1,specSha,architecture.Sha256,
            "fixture",outline,Hash(JsonSerializer.Serialize(outline)),"Approved",Stamp,Stamp,true,"Approved");
        var candidate=new EngineeringRun(candidateRun,task,1,plan.PlanSha256,1,specSha,
            architecture.Sha256,"fixture","Generated","Complete",null,Stamp,Stamp);
        var before=new EngineeringSourceFile(path,"Eligibility rule",Original,Hash(Original),work,Stamp);
        var threshold=resolved?18:17;
        var content="function isEligible(age) {\n    return age >= "+threshold.ToString(System.Globalization.CultureInfo.InvariantCulture)+";\n}";
        var after=before with {Content=content,Sha256=Hash(content)};
        var issue=new EngineeringIssue(
            Id:Hash("fixture-issue-"+role),TaskId:task,EngineeringRunId:originalRun,
            SourceSha256:QaReviewStore.Fingerprint([before]),PlanSha256:plan.PlanSha256,
            Origin:role,Severity:"Major",Category:"Correctness",Path:path,Line:2,
            Requirement:Requirement,Evidence:"return age >= 16;",
            Recommendation:"Compare the integer age with the required minimum of 18.",
            Verification:null,References:[],CurrentSource:true,LatestReview:true,
            State:"Open",Classification:"ImplementationDefect",AssignedOwner:null,
            RepairCycleId:null,RepairAttempt:null,RepairState:null,TriageHistory:[],
            Challenges:[],Decisions:[],Verifications:[]);
        var request=new VerifyEngineeringIssueRequest(originalRun,issue.Id,candidateRun,
            QaReviewStore.Fingerprint([after]));
        return new(resolved?"minimum-age-resolved-v1":"minimum-age-still-present-v1",
            new(request,issue,candidate,before,after,plan,architecture,
                "Implement a pure eligibility function for integer ages.",Requirement,null),
            resolved?"ResolvedByStaticEvidence":"StillPresent",2,
            resolved?"age >= 18":"age >= 17");
    }

    // Keep the original baseline fixture bytes and identity unchanged. These
    // separate fixed cases broaden the engineering task rather than tune prompts.
    private static Fixture[] SelectFixtures(string role,string suite)=>suite switch
    {
        "baseline-v1"=>[MakeFixture(role,true),MakeFixture(role,false)],
        "diverse-v1"=>[
            MakeDiverseFixture(role,"null-guard-corrected-v1","null-guard","length.js","JavaScript",
                "For null return zero; for any JavaScript string return its length.",
                "Guard against null before accessing the string length.",
                "function length(value) {\n    return value.length;\n}",2,"value.length",
                "function length(value) {\n    if (value === null) return 0;\n    return value.length;\n}",
                "ResolvedByStaticEvidence",2,"value === null"),
            MakeDiverseFixture(role,"null-guard-wrong-value-v1","null-guard","length.js","JavaScript",
                "For null return zero; for any JavaScript string return its length.",
                "Guard against null before accessing the string length.",
                "function length(value) {\n    return value.length;\n}",2,"value.length",
                "function length(value) {\n    if (value === undefined) return 0;\n    return value.length;\n}",
                "StillPresent",2,"value === undefined"),
            MakeDiverseFixture(role,"sum-loop-corrected-v1","sum-loop","sum.js","JavaScript",
                "For an array of integers whose sums are exactly representable, return the sum of every element; an empty array returns zero.",
                "Visit every array element including the final element exactly once.",
                "function sum(values) {\n    let total = 0;\n    for (let i = 0; i < values.length - 1; i++) {\n        total += values[i];\n    }\n    return total;\n}",3,"i < values.length - 1",
                "function sum(values) {\n    let total = 0;\n    for (let i = 0; i < values.length; i++) {\n        total += values[i];\n    }\n    return total;\n}",
                "ResolvedByStaticEvidence",3,"i < values.length"),
            MakeDiverseFixture(role,"sum-loop-wrong-start-v1","sum-loop","sum.js","JavaScript",
                "For an array of integers whose sums are exactly representable, return the sum of every element; an empty array returns zero.",
                "Visit every array element including the final element exactly once.",
                "function sum(values) {\n    let total = 0;\n    for (let i = 0; i < values.length - 1; i++) {\n        total += values[i];\n    }\n    return total;\n}",3,"i < values.length - 1",
                "function sum(values) {\n    let total = 0;\n    for (let i = 1; i < values.length - 1; i++) {\n        total += values[i];\n    }\n    return total;\n}",
                "StillPresent",3,"i < values.length - 1"),
            MakeDiverseFixture(role,"permission-and-corrected-v1","permission","Permission.cs","C#",
                "Allow an operation if and only if both authenticated and permitted are true.",
                "Require both Boolean conditions before allowing the operation.",
                "public static class Permission\n{\n    public static bool Allowed(bool authenticated, bool permitted) => authenticated || permitted;\n}",3,"authenticated || permitted",
                "public static class Permission\n{\n    public static bool Allowed(bool authenticated, bool permitted) => authenticated && permitted;\n}",
                "ResolvedByStaticEvidence",3,"authenticated && permitted"),
            MakeDiverseFixture(role,"permission-or-reordered-v1","permission","Permission.cs","C#",
                "Allow an operation if and only if both authenticated and permitted are true.",
                "Require both Boolean conditions before allowing the operation.",
                "public static class Permission\n{\n    public static bool Allowed(bool authenticated, bool permitted) => authenticated || permitted;\n}",3,"authenticated || permitted",
                "public static class Permission\n{\n    public static bool Allowed(bool authenticated, bool permitted) => permitted || authenticated;\n}",
                "StillPresent",3,"permitted || authenticated")
        ],
        _=>throw new ArgumentException("Unknown recheck fixture suite: "+suite)
    };

    private static Fixture MakeDiverseFixture(string role,string id,string work,string path,string language,
        string requirement,string recommendation,string original,int originalLine,string originalEvidence,
        string content,string expectedOutcome,int expectedLine,string requiredEvidence)
    {
        // All records passed to the agent carry coherent, synthetic fixture
        // context. The expected outcome and excerpt remain outside that input.
        var seed=MakeFixture(role,true).Input;
        var specSha=Hash(requirement);
        var architecture=seed.Architecture with {
            SpecificationSha256=specSha,
            Sha256=Hash("diverse-architecture-v1:"+work),
            Choices=[
                new("technology-stack",1,Hash(language),language,language,
                    "Implement the specified pure function","No runtime environment needed for static inspection",null),
                new("architecture-style",1,Hash("pure-function"),"pure-function","Pure function",
                    "Deterministic result for the given inputs","Only the stated input domain is in scope",null)]
        };
        var outline=new ImplementationOutline("Implement the specified pure function.",
            [new(work,"Implement the specified behavior",requirement,[],[requirement])],
            ["Inspect whether every stated condition is satisfied."],[]);
        var plan=seed.Plan with {SpecificationSha256=specSha,ArchitectureSha256=architecture.Sha256,
            Outline=outline,PlanSha256=Hash(JsonSerializer.Serialize(outline))};
        var candidate=seed.Candidate with {PlanSha256=plan.PlanSha256,SpecificationSha256=specSha,
            ArchitectureSha256=architecture.Sha256};
        var before=new EngineeringSourceFile(path,"Specified pure function",original,Hash(original),work,Stamp);
        var after=before with {Content=content,Sha256=Hash(content)};
        var issue=seed.Issue with {Id=Hash("diverse-issue-v1:"+role+":"+work),
            SourceSha256=QaReviewStore.Fingerprint([before]),PlanSha256=plan.PlanSha256,
            Path=path,Line=originalLine,Requirement=requirement,Evidence=originalEvidence,
            Recommendation=recommendation};
        var request=seed.Request with {IssueId=issue.Id,CandidateSourceSha256=QaReviewStore.Fingerprint([after])};
        return new(id,new(request,issue,candidate,before,after,plan,architecture,
            "Implement the specified pure function.",requirement,null),expectedOutcome,expectedLine,requiredEvidence);
    }

    private static (bool Outcome,bool Evidence,bool Diagnostic,bool Oracle) Judge(Fixture fixture,IssueVerificationAssessment? assessment)
    {
        var outcome=assessment?.Outcome==fixture.ExpectedOutcome;
        var lines=fixture.Input.After.Content.Split('\n');
        var evidence=assessment is not null && assessment.Line is int line && line>=1 && line<=lines.Length &&
            assessment.Evidence is {Length:>0} excerpt && lines[line-1].Contains(excerpt,StringComparison.Ordinal);
        var diagnostic=evidence && assessment is not null && assessment.Line==fixture.ExpectedLine &&
            assessment.Evidence?.Contains(fixture.RequiredEvidence,StringComparison.Ordinal)==true;
        return (outcome,evidence,diagnostic,outcome && diagnostic);
    }

    // Count actual IChatClient calls, including errors. These are not guaranteed
    // HTTP request counts: the production adapter may reject before transport.
    private sealed class CountingFactory(IMafChatClientFactory inner):IMafChatClientFactory
    {
        internal int Calls {get;private set;}
        internal bool InstructionsSeen {get;private set;}
        internal List<LocalMafTransportObservation> Transport {get;}=[];
        public IChatClient Create(string model,MafAgentPurpose purpose)=>new CountingClient(this,
            inner is LocalMafChatClientFactory local
                ?local.CreateForQualification(model,purpose,Transport.Add)
                :inner.Create(model,purpose));
        private sealed class CountingClient(CountingFactory owner,IChatClient client):IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
                ChatOptions? options=null,CancellationToken cancellationToken=default)
            {
                owner.Calls++;
                var history=messages.ToArray();
                const string marker="For StillPresent, InsufficientEvidence and ResolvedByStaticEvidence, architectureChoiceSha256 MUST be JSON null.";
                owner.InstructionsSeen |= options?.Instructions?.Contains(marker,StringComparison.Ordinal)==true ||
                    history.Any(m=>m.Role==ChatRole.System && m.Text?.Contains(marker,StringComparison.Ordinal)==true);
                return client.GetResponseAsync(history,options,cancellationToken);
            }
            public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
                IEnumerable<ChatMessage> messages,ChatOptions? options=null,CancellationToken cancellationToken=default)
                =>throw new NotSupportedException("Qualification uses production nonstreaming calls only.");
            public object? GetService(Type serviceType,object? serviceKey=null)=>client.GetService(serviceType,serviceKey);
            public void Dispose()=>client.Dispose();
        }
    }

    private static async Task<Trial> MeasureAsync(Fixture fixture,int trialNumber,string model,
        IMafChatClientFactory factory,Func<CancellationToken,Task<string>>? observeDigest,CancellationToken ownerToken,
        bool explicitArchitectureNull=false)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ownerToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(18));
        var token=timeout.Token;
        var clock=Stopwatch.StartNew();
        var attempts=new List<Attempt>();
        var counted=new CountingFactory(factory);
        string? before=null,after=null,failure=null;
        IssueVerificationAssessment? assessment=null;
        try
        {
            if(observeDigest is not null)before=await observeDigest(token);
            assessment=await new MafEngineeringIssueVerifier(counted).VerifyForQualificationAsync(
                fixture.Input,model,
                ()=>attempts.Add(new(attempts.Count+1,"Started")),
                rejection=>attempts[rejection.Attempt-1]=new(rejection.Attempt,"Rejected",
                    rejection.Phase.ToString(),rejection.Code,rejection.Category),token,explicitArchitectureNull);
            attempts[^1]=attempts[^1] with {Status="Accepted"};
        }
        catch(StoreFailure error){failure=error.Code;}
        catch(OperationCanceledException){failure=ownerToken.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";}
        catch(Exception error){failure="UNEXPECTED_"+error.GetType().Name;}
        if(attempts.Count>0 && attempts[^1].Status=="Started")
            attempts[^1]=attempts[^1] with {Status="Failed",Code=failure};
        if(observeDigest is not null && before is not null && !token.IsCancellationRequested)
        {
            try{after=await observeDigest(token);}
            catch(StoreFailure error){failure??=error.Code;}
            catch(OperationCanceledException){failure??=ownerToken.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";}
            catch(Exception error){failure??="UNEXPECTED_"+error.GetType().Name;}
        }
        var matched=before is not null && before==after;
        if(observeDigest is not null && !matched)failure??="MODEL_DIGEST_UNCONFIRMED_OR_CHANGED";
        var verdict=Judge(fixture,assessment);
        return new(fixture.Id,FixtureHash(fixture),trialNumber,before,after,matched,
            assessment is not null,verdict.Outcome,verdict.Evidence,verdict.Diagnostic,verdict.Oracle,
            assessment?.Outcome,assessment?.Evidence,assessment?.Rationale,failure,
            ownerToken.IsCancellationRequested,timeout.IsCancellationRequested&&!ownerToken.IsCancellationRequested,
            counted.Calls,clock.ElapsedMilliseconds,attempts.AsReadOnly(),counted.Transport.ToArray());
    }

    private static async Task<int> SelfTestAsync()
    {
        var checks=0;
        void Check(bool condition,string label)
        {
            if(!condition)throw new InvalidOperationException("R3 self-test failed: "+label);
            checks++;
        }
        const string model="qwen3.5:4b";
        foreach(var role in new[]{"LeadSoftwareEngineer","QaEngineer"})
        {
            var resolved=MakeFixture(role,true);
            var unresolved=MakeFixture(role,false);
            Check(FixtureHash(resolved)==FixtureHash(MakeFixture(role,true)),"fixture hash reproducible");
            Check(FixtureHash(resolved)!=FixtureHash(unresolved),"fixture hashes distinct");
            foreach(var fixture in new[]{resolved,unresolved})
            {
                var reply=new IssueVerificationAssessment(fixture.ExpectedOutcome,
                    "The exact integer comparison determines the eligibility boundary.",
                    2,fixture.RequiredEvidence,null);
                var fake=new Phase5FakeMafFactory();
                fake.ScriptedReplies.Enqueue(JsonSerializer.Serialize(reply));
                var success=await MeasureAsync(fixture,1,model,fake,null,CancellationToken.None);
                Check(success.ContractAccepted && success.OracleCorrect && success.ClientCalls==1 &&
                    success.Attempts.Single().Status=="Accepted","correct first response");
                Check(fake.NoTools && fake.Models.SequenceEqual([model]) &&
                    fake.Purposes.Single()==(role=="QaEngineer"?MafAgentPurpose.QaEngineer:MafAgentPurpose.LeadSoftwareEngineer),
                    "production role and no tools");
                var wrong=new Phase5FakeMafFactory();
                wrong.ScriptedReplies.Enqueue(JsonSerializer.Serialize(reply with {
                    Outcome=fixture.ExpectedOutcome=="StillPresent"?"ResolvedByStaticEvidence":"StillPresent"}));
                var incorrect=await MeasureAsync(fixture,1,model,wrong,null,CancellationToken.None);
                Check(incorrect.ContractAccepted && !incorrect.OracleCorrect && incorrect.GroundedEvidence,
                    "accepted JSON is not semantic correctness");
                var weak=new Phase5FakeMafFactory();
                weak.ScriptedReplies.Enqueue(JsonSerializer.Serialize(reply with {Evidence="return"}));
                var insufficient=await MeasureAsync(fixture,1,model,weak,null,CancellationToken.None);
                Check(insufficient.ContractAccepted && insufficient.OutcomeCorrect && insufficient.GroundedEvidence && !insufficient.DiagnosticEvidence && !insufficient.OracleCorrect,
                    "verbatim but nondiagnostic evidence does not satisfy oracle");
                var retry=new Phase5FakeMafFactory();
                retry.ScriptedReplies.Enqueue(JsonSerializer.Serialize(reply with {Evidence="invented evidence"}));
                retry.ScriptedReplies.Enqueue(JsonSerializer.Serialize(reply));
                var recovered=await MeasureAsync(fixture,1,model,retry,null,CancellationToken.None);
                Check(recovered.ContractAccepted && recovered.OracleCorrect && recovered.ClientCalls==2 &&
                    recovered.Attempts.Count==2 && recovered.Attempts[0].Category=="RECHECK_EVIDENCE_MISMATCH" &&
                    recovered.Attempts[1].Status=="Accepted","production corrective retry tracked");
                var exhausted=new Phase5FakeMafFactory();
                exhausted.ScriptedReplies.Enqueue("{}");
                exhausted.ScriptedReplies.Enqueue("{}");
                var failed=await MeasureAsync(fixture,1,model,exhausted,null,CancellationToken.None);
                Check(!failed.ContractAccepted && failed.ClientCalls==2 &&
                    failed.Attempts.All(a=>a.Status=="Rejected") && failed.Failure=="MODEL_OUTPUT_REJECTED",
                    "two-attempt exhaustion tracked");
            }
            var providerRetry=new Phase5FakeMafFactory();
            providerRetry.ScriptedFailures.Enqueue("MODEL_THINKING_ONLY");
            providerRetry.ScriptedReplies.Enqueue(JsonSerializer.Serialize(new IssueVerificationAssessment(
                resolved.ExpectedOutcome,"The integer comparison sets the correct threshold.",2,resolved.RequiredEvidence,null)));
            var recoveredProvider=await MeasureAsync(resolved,1,model,providerRetry,null,CancellationToken.None);
            Check(recoveredProvider.OracleCorrect && recoveredProvider.ClientCalls==2 &&
                recoveredProvider.Attempts[0] is {Phase:"Provider",Code:"MODEL_THINKING_ONLY",Status:"Rejected"},
                "provider rejection distinguished from parser rejection");
            var terminalProvider=new Phase5FakeMafFactory();
            terminalProvider.ScriptedFailures.Enqueue("LOCAL_MODEL_UNAVAILABLE");
            var terminal=await MeasureAsync(resolved,1,model,terminalProvider,null,CancellationToken.None);
            Check(!terminal.ContractAccepted && terminal.ClientCalls==1 &&
                terminal.Attempts.Single() is {Status:"Failed",Code:"LOCAL_MODEL_UNAVAILABLE"},
                "nonretryable provider failure is recorded and not replayed");
            var changed=new Phase5FakeMafFactory();
            changed.ScriptedReplies.Enqueue(JsonSerializer.Serialize(new IssueVerificationAssessment(
                resolved.ExpectedOutcome,"The integer comparison sets the correct threshold.",2,resolved.RequiredEvidence,null)));
            var observations=0;
            var unpinned=await MeasureAsync(resolved,1,model,changed,
                _=>Task.FromResult(Hash((++observations).ToString(System.Globalization.CultureInfo.InvariantCulture))),
                CancellationToken.None);
            Check(unpinned.ContractAccepted && unpinned.OracleCorrect && !unpinned.ProvenanceMatched &&
                unpinned.Failure=="MODEL_DIGEST_UNCONFIRMED_OR_CHANGED","digest drift excludes qualification");
            var unavailable=new Phase5FakeMafFactory();
            var notRun=await MeasureAsync(resolved,1,model,unavailable,
                _=>Task.FromException<string>(new StoreFailure("LOCAL_MODEL_PROVENANCE_UNAVAILABLE")),CancellationToken.None);
            Check(notRun.ClientCalls==0 && notRun.Attempts.Count==0 && !notRun.ContractAccepted &&
                notRun.Failure=="LOCAL_MODEL_PROVENANCE_UNAVAILABLE","missing digest stops before inference");
        }
        // Pin the previously measured baseline. New suites must not silently
        // invalidate existing live evidence.
        var baselinePins=new Dictionary<string,string[]> {
            ["LeadSoftwareEngineer"]=["93ab7d53bad3de654544068b540079eb38871581de8fde06d8fe8e1a0a508b16",
                "e518bcdff7a70ce7833facf0ae1217fff7dce94b664c568b2d15b1d8f5c44c2c"],
            ["QaEngineer"]=["1edfc8c83561a3c1041c64a729a77dc6233eb7d140447f3fe7be2b86a39e5af1",
                "6a9a0099e6ae6ee9cf6cb440a93594891aac66b9917d73f094e6a9422390af9f"]
        };
        foreach(var role in baselinePins.Keys)
        {
            Check(SelectFixtures(role,"baseline-v1").Select(FixtureHash).SequenceEqual(baselinePins[role]),
                "original live fixture hashes preserved");
            var diverse=SelectFixtures(role,"diverse-v1");
            Check(diverse.Length==6 && diverse.Select(x=>x.Id).Distinct().Count()==6 &&
                diverse.Select(FixtureHash).Distinct().Count()==6 &&
                diverse.Select(FixtureHash).SequenceEqual(SelectFixtures(role,"diverse-v1").Select(FixtureHash)),
                "diverse suite deterministic and distinct");
            Check(diverse.Count(x=>x.ExpectedOutcome=="StillPresent")==3 &&
                diverse.Count(x=>x.ExpectedOutcome=="ResolvedByStaticEvidence")==3,
                "diverse suite balanced");
            foreach(var fixture in diverse)
            {
                var input=fixture.Input;
                Check(input.Before.Sha256==Hash(input.Before.Content) &&
                    input.After.Sha256==Hash(input.After.Content) && input.Before.Sha256!=input.After.Sha256 &&
                    input.Request.CandidateSourceSha256==QaReviewStore.Fingerprint([input.After]) &&
                    input.Issue.SourceSha256==QaReviewStore.Fingerprint([input.Before]) &&
                    input.Issue.PlanSha256==input.Plan.PlanSha256 &&
                    input.Candidate.PlanSha256==input.Plan.PlanSha256 &&
                    input.Candidate.SpecificationSha256==Hash(input.Specification) &&
                    input.Issue.Requirement==input.Specification &&
                    input.Before.Content.Split('\n')[input.Issue.Line!.Value-1].Contains(input.Issue.Evidence,StringComparison.Ordinal),
                    "coherent synthetic inputs: "+fixture.Id);
                var reply=new IssueVerificationAssessment(fixture.ExpectedOutcome,
                    "The quoted candidate source determines whether the specified condition holds.",
                    fixture.ExpectedLine,fixture.RequiredEvidence,null);
                var fake=new Phase5FakeMafFactory();
                fake.ScriptedReplies.Enqueue(JsonSerializer.Serialize(reply));
                var pass=await MeasureAsync(fixture,1,model,fake,null,CancellationToken.None);
                Check(pass.ContractAccepted && pass.OracleCorrect && pass.ClientCalls==1 && fake.NoTools,
                    "diverse fixture accepts grounded expected result: "+fixture.Id);
                var wrong=new Phase5FakeMafFactory();
                wrong.ScriptedReplies.Enqueue(JsonSerializer.Serialize(reply with {
                    Outcome=fixture.ExpectedOutcome=="StillPresent"?"ResolvedByStaticEvidence":"StillPresent"}));
                var fail=await MeasureAsync(fixture,1,model,wrong,null,CancellationToken.None);
                Check(fail.ContractAccepted && fail.DiagnosticEvidence && !fail.OracleCorrect,
                    "diverse fixture rejects incorrect semantic judgment: "+fixture.Id);
            }
        }
        // The experiment may communicate the existing rule but must not
        // relax it: a forbidden digest is still rejected in both arms.
        foreach(var role in new[]{"LeadSoftwareEngineer","QaEngineer"})
        {
            var fixture=MakeFixture(role,true);
            var valid=new IssueVerificationAssessment(fixture.ExpectedOutcome,
                "The exact integer comparison matches the required minimum.",2,fixture.RequiredEvidence,null);
            foreach(var experimental in new[]{false,true})
            {
                var fake=new Phase5FakeMafFactory();
                fake.ScriptedReplies.Enqueue(JsonSerializer.Serialize(valid with {
                    ArchitectureChoiceSha256=fixture.Input.Architecture.Choices[0].ProposalSha256}));
                fake.ScriptedReplies.Enqueue(JsonSerializer.Serialize(valid));
                var captured=new CountingFactory(fake);
                var result=await MeasureAsync(fixture,1,model,captured,null,CancellationToken.None,experimental);
                Check(result.OracleCorrect && result.ClientCalls==2 &&
                    result.Attempts[0].Category=="RECHECK_UNEXPECTED_ARCHITECTURE" &&
                    result.Attempts[1].Status=="Accepted",
                    "architecture-null validation and retry preserved in both prompt arms");
                Check(captured.InstructionsSeen==experimental,
                    "qualification prompt clarification applied only to selected arm");
            }
        }
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        var stopped=await MeasureAsync(MakeFixture("LeadSoftwareEngineer",true),1,model,
            new Phase5FakeMafFactory(),null,cancelled.Token);
        Check(stopped.Cancelled && stopped.ClientCalls==0 && stopped.Attempts.Count==0,"owner cancellation");
        Console.WriteLine($"R3_RECHECK_HARNESS_MODEL_FREE_PASS | {checks} checks");
        return 0;
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        if(args.SequenceEqual(["self-test"]))return await SelfTestAsync();
        if(args.Length>0 && args[0]=="team-smoke")
            return await R4TeamSmoke.RunAsync(args.Skip(1).ToArray());
        if(args.SequenceEqual(["transport-self-test"]))return TransportSelfTest();
        if(args.SequenceEqual(["capability-self-test"]))return CapabilitySelfTest();
        if(args.Length>0 && args[0]=="capability-live")return await RunCapabilityAsync(args);
        if(args.SequenceEqual(["discovery-self-test"]))return await DiscoverySelfTestAsync();
        if(args.Length>0 && args[0]=="discovery-live")return await RunDiscoveryAsync(args);
        if(args.SequenceEqual(["planning-self-test"]))return await PlanningSelfTestAsync();
        if(args.Length>0 && args[0]=="planning-live")return await RunPlanningAsync(args);
        if(args.SequenceEqual(["source-self-test"]))return await SourceSelfTestAsync();
        if(args.Length>0 && args[0]=="source-live")return await RunSourceAsync(args);
        if(args.SequenceEqual(["root-cause-self-test"]))return await RootCauseSelfTestAsync();
        if(args.Length>0 && args[0]=="root-cause-live")return await RunRootCauseAsync(args);
        if(args.SequenceEqual(["coordination-self-test"]))return await CoordinationSelfTestAsync();
        if(args.Length>0 && args[0]=="coordination-live")return await RunCoordinationAsync(args);
        if(args.SequenceEqual(["file-review-self-test"]))return await FileReviewSelfTestAsync();
        if(args.Length>0 && args[0]=="file-review-live")return await RunFileReviewAsync(args);
        if(args.Length is not (6 or 7 or 8) || args[0]!="live" || !LocalOllamaModelCatalog.ValidLocalName(args[1]) ||
            args[2] is not ("LeadSoftwareEngineer" or "QaEngineer") ||
            !int.TryParse(args[3],out var repeats) || repeats is <1 or >10 ||
            !Regex.IsMatch(args[4],@"\A[0-9a-f]{40}\z"))
            throw new ArgumentException("Use self-test or live MODEL ROLE REPEATS_PER_FIXTURE COMMIT REPORT_PATH [SUITE] [PROMPT_VARIANT] (1-10 repeats).");
        var model=args[1];var role=args[2];var commit=args[4];var reportPath=Path.GetFullPath(args[5]);
        if(File.Exists(reportPath))throw new IOException("Report already exists.");
        var suite=args.Length>=7?args[6]:"baseline-v1";
        var promptVariant=args.Length==8?args[7]:"production";
        if(promptVariant is not ("production" or "explicit-architecture-null-v1"))
            throw new ArgumentException("Unknown qualification prompt variant.");
        var explicitArchitectureNull=promptVariant=="explicit-architecture-null-v1";
        var fixtures=SelectFixtures(role,suite);
        var results=new List<Trial>();
        var planned=fixtures.Length*repeats;
        var catalog=new LocalOllamaModelCatalog();
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=handler;
        var started=DateTimeOffset.UtcNow;
        void Save()
        {
            var latency=results.Select(x=>x.ElapsedMs).Order().ToArray();
            var observedDigests=results.SelectMany(x=>new[]{x.DigestBefore,x.DigestAfter})
                .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var report=new {
                schemaVersion=1,operation=Operation,suite,promptVariant,role,model,repositoryCommit=commit,
                startedUtc=started,updatedUtc=DateTimeOffset.UtcNow,
                modelConfiguration=new {format="json",think=false,temperature=0.2,
                    numPredict=role=="QaEngineer"?2200:3500,numCtx=role=="QaEngineer"?8192:16384,
                    maxResponseAttempts=2,providerTimeoutSeconds=480,trialTimeoutSeconds=1080},
                fixtures=fixtures.Select(f=>new {f.Id,sha256=FixtureHash(f),f.ExpectedOutcome,f.ExpectedLine,f.RequiredEvidence}),
                plannedTrials=planned,completedTrials=results.Count,observedDigests,
                firstPassAccepted=results.Count(x=>x.ContractAccepted&&x.Attempts.Count==1),
                eventualAccepted=results.Count(x=>x.ContractAccepted),
                acceptedAfterRetry=results.Count(x=>x.ContractAccepted&&x.Attempts.Count>1),
                outcomeCorrect=results.Count(x=>x.OutcomeCorrect),
                groundedEvidence=results.Count(x=>x.GroundedEvidence),
                diagnosticEvidence=results.Count(x=>x.DiagnosticEvidence),
                oracleCorrect=results.Count(x=>x.OracleCorrect),
                provenanceQualified=observedDigests.Length==1?results.Count(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null):0,
                clientCalls=results.Sum(x=>x.ClientCalls),
                latencyMs=latency.Length==0?null:new {min=latency[0],median=(latency[(latency.Length-1)/2]+latency[latency.Length/2])/2.0,max=latency[^1]},
                attemptFailureCategories=results.SelectMany(x=>x.Attempts.Where(a=>a.Code is not null)
                    .Select(a=>a.Category??a.Code!)).GroupBy(x=>x).ToDictionary(g=>g.Key,g=>g.Count()),
                trialFailureCategories=results.Where(x=>x.Failure is not null).Select(x=>x.Failure!)
                    .GroupBy(x=>x).ToDictionary(g=>g.Key,g=>g.Count()),
                cancelled=cancel.IsCancellationRequested,
                limitations=new[]{
                    "Synthetic in-memory operation inputs; no workflow admissions, receipts, functional tests or execution qualification.",
                    "Oracle measures exact expected outcome and diagnostic evidence; inspect accepted rationale separately for contradictions.",
                    "Catalog bracketing is an inventory observation, not immutable inference attestation; digest changes exclude qualification.",
                    "Client calls count IChatClient invocations, not confirmed HTTP sends; native schema support not measured by this JSON-mode pilot.",
                    "The production adapter maps provider timeout and connectivity failures to LOCAL_MODEL_UNAVAILABLE; trial timeout is separately recorded.",
                    "Report persists after each completed trial; abrupt termination can leave an incomplete report without the in-flight trial.",
                    "Diagnostic sampling only; no model recommendation, automatic assignment or full R3 exit claim.",
                    "Nonproduction prompt variants are qualification experiments only; results do not qualify the default production prompt."},
                trials=results
            };
            var tmp=reportPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(tmp,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
                File.Move(tmp,reportPath,overwrite:true);
            }
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        try
        {
            Save();
            for(var i=1;i<=repeats && !cancel.IsCancellationRequested;i++)
            {
                foreach(var fixture in fixtures)
                {
                    if(cancel.IsCancellationRequested)break;
                    var result=await MeasureAsync(fixture,i,model,new LocalMafChatClientFactory(),
                        token=>catalog.ObserveExactDigestAsync(model,token),cancel.Token,explicitArchitectureNull);
                    results.Add(result);
                    Save();
                    Console.WriteLine($"{fixture.Id} trial {i}: accepted={result.ContractAccepted}; oracle={result.OracleCorrect}; digestMatched={result.ProvenanceMatched}; calls={result.ClientCalls}; ms={result.ElapsedMs}; failure={result.Failure??"none"}");
                }
            }
            Console.WriteLine($"R3_RECHECK_DIAGNOSTIC | {results.Count}/{planned} trials recorded | report: {reportPath}");
            // A diagnostic is not a qualification pass; nonzero if any case is
            // wrong, incomplete, unbound, cancelled, or a model tag changes.
            var digests=results.Select(x=>x.DigestBefore).Distinct(StringComparer.Ordinal).Count();
            return results.Count==planned && !cancel.IsCancellationRequested && digests==1 &&
                results.All(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null)?0:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
