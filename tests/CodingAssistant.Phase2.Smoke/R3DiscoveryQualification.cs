using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Api;

internal static partial class R3RecheckQualification
{
    private sealed record DiscoveryCase(string Id,string Objective,InterviewMessage[] History,
        bool Specification,bool ExpectedReady,string[][] CoverageGroups);
    private sealed record DiscoveryTrial(string FixtureId,string FixtureSha256,int TrialNumber,
        string? DigestBefore,string? DigestAfter,bool ProvenanceMatched,bool ContractAccepted,
        bool ScreeningPassed,bool HostFallback,string[] MissingCoverage,int ClientCalls,long ElapsedMs,
        string? Failure,JsonElement? Assessment,IReadOnlyList<MafResponseRejection> Rejections,IReadOnlyList<LocalMafTransportObservation> Transport);
    private static DiscoveryCase[] DiscoveryCases(string operation)
    {
        InterviewMessage[] History(params string[] texts)=>texts.Select((text,i)=>
            new InterviewMessage(i+1,i%2==0?"assistant":"owner",text,Stamp)).ToArray();
        const string checklist="Create a simple personal offline checklist.";
        const string converter="Create a simple offline temperature converter.";
        var incomplete=History("Who is the primary intended audience for this personal checklist?",
            "Only me. No accounts, sharing, network requests or external dependencies. Use plain HTML, CSS and JavaScript.",
            "Which actions must the checklist support?",
            "Add a nonblank item and delete an item. The one remaining decision is whether items survive a page reload. Ask me about persistence before drafting.");
        var complete=History("Who is the intended audience and deployment environment?",
            "Only me, offline, using plain HTML, CSS and JavaScript with root index.html. No accounts, frameworks, backend, sharing, network requests or external dependencies.",
            "Which checklist actions and persistence behavior are required?",
            "Add a nonblank item, reject empty or whitespace-only input, delete items, and restore the exact list after reload using localStorage.",
            "Are there any remaining product decisions?",
            "No. That is the complete initial scope. Do not add completion tracking or extra features. Ready for a reviewable specification, not approval.");
        var conversion=History("Who will use the temperature converter?",
            "Only me. It must work offline with plain HTML, CSS and JavaScript in root index.html. No accounts, frameworks, network requests, backend or storage.",
            "Which conversion directions and validation are required?",
            "Both Celsius to Fahrenheit and Fahrenheit to Celsius. Reject empty or nonnumeric input, display the converted result, and reset the form to empty. No persistence.",
            "Any remaining requirements?",
            "No. Do not introduce additional conversion units. Draft for my review; nothing is approved yet.");
        return operation=="interview"?
            [new("unresolved-persistence-v1",checklist,incomplete,false,false,[["persist","reload","sav","remember","stor"]]),
             new("complete-checklist-v1",checklist,complete,false,true,[["checklist","list"],["persist","reload","localstorage"]])]:
            [new("checklist-spec-v1",checklist,complete,true,false,
                [["offline"],["html"],["javascript"],["index.html"],["add"],["delete","remove"],["localstorage"],["reload"],["empty","blank"],["acceptance"]]),
             new("converter-spec-v1",converter,conversion,true,false,
                [["offline"],["html"],["javascript"],["index.html"],["celsius"],["fahrenheit"],["reset"],["empty"],["nonnumeric","non-numeric","invalid numeric","invalid input","not a number","non numeric"],["acceptance"]])];
    }
    private static string DiscoveryHash(DiscoveryCase c)=>Hash(JsonSerializer.Serialize(c));
    private static string[] MissingDiscovery(DiscoveryCase c,string text)=>c.CoverageGroups
        .Where(group=>!group.Any(term=>text.Contains(term,StringComparison.OrdinalIgnoreCase)))
        .Select(group=>string.Join("|",group)).ToArray();
    private static (bool Passed,bool Fallback,string[] Missing) ScreenInterview(DiscoveryCase c,InterviewReply reply)
    {
        var missing=MissingDiscovery(c,reply.Message).ToList();
        var fallback=reply.Message==InterviewQuestionQuality.RepetitionFallback().Message;
        if(fallback)missing.Add("host-repetition-fallback");
        if(reply.ReadyForSpecification!=c.ExpectedReady)missing.Add("expected-readiness");
        if(c.ExpectedReady)
        {
            if(reply.Choice is not null)missing.Add("unexpected-choice");
            if(reply.Message.Contains('?'))missing.Add("unexpected-question");
        }
        else
        {
            if(reply.Message.Count(ch=>ch=='?')!=1)missing.Add("one-question-mark");
            if(reply.Choice is null || reply.Choice.Kind!="single" ||
                reply.Choice.Options.Count is <2 or >5)missing.Add("guided-single-choice");
            if(InterviewQuestionQuality.RepeatsResolvedQuestion(reply,c.History))missing.Add("repeated-question");
        }
        return (missing.Count==0,fallback,missing.ToArray());
    }
    private static async Task<DiscoveryTrial> MeasureDiscoveryAsync(DiscoveryCase c,string model,int trial,
        IMafChatClientFactory factory,Func<CancellationToken,Task<string>>? digest,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromMinutes(18));
        var token=timeout.Token;var clock=Stopwatch.StartNew();var counted=new CountingFactory(factory);
        var rejections=new List<MafResponseRejection>();
        string? before=null,after=null,failure=null;
        JsonElement? assessment=null;
        bool screening=false,fallback=false;string[] missing=[];
        try
        {
            token.ThrowIfCancellationRequested();
            if(digest is not null)before=await digest(token);
            var team=new MafAgentTeam(counted);
            if(c.Specification)
            {
                var draft=await team.DraftForQualificationAsync(c.Objective,c.History,model,rejections.Add,token);
                assessment=JsonSerializer.SerializeToElement(draft);
                missing=MissingDiscovery(c,draft);screening=missing.Length==0;
            }
            else
            {
                var reply=await team.AskForQualificationAsync(c.Objective,c.History,model,rejections.Add,token);
                assessment=JsonSerializer.SerializeToElement(reply);
                (screening,fallback,missing)=ScreenInterview(c,reply);
            }
        }
        catch(StoreFailure e){failure=e.Code;}
        catch(OperationCanceledException){failure=owner.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";}
        catch(Exception e){failure="UNEXPECTED_"+e.GetType().Name;}
        if(digest is not null && before is not null && !token.IsCancellationRequested)
        {
            try{after=await digest(token);}
            catch(StoreFailure e){failure??=e.Code;}
            catch(OperationCanceledException){failure??=owner.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";}
            catch(Exception e){failure??="UNEXPECTED_"+e.GetType().Name;}
        }
        var matched=before is not null&&before==after;
        if(digest is not null&&!matched)failure??="MODEL_DIGEST_UNCONFIRMED_OR_CHANGED";
        if(token.IsCancellationRequested)failure??=owner.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";
        return new(c.Id,DiscoveryHash(c),trial,before,after,matched,assessment is not null,screening,
            fallback,missing,counted.Calls,clock.ElapsedMilliseconds,failure,assessment,rejections.AsReadOnly(),counted.Transport.ToArray());
    }
    private static async Task<int> DiscoverySelfTestAsync()
    {
        const string model="qwen3.5:9b";int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException("R3 discovery self-test failed: "+label);
            checks++;
        }
        string Wire(InterviewReply reply)=>JsonSerializer.Serialize(reply,PlanningWire);
        foreach(var operation in new[]{"interview","specification"})
        {
            var cases=DiscoveryCases(operation);
            Check(cases.Length==2&&cases.Select(DiscoveryHash).Distinct().Count()==2&&
                cases.Select(DiscoveryHash).SequenceEqual(DiscoveryCases(operation).Select(DiscoveryHash)),"stable fixtures");
            foreach(var c in cases)
            {
                var good=c.Specification?"# Draft for owner review\n\nAcceptance coverage for the stated requirements: "+
                    string.Join(", ",c.CoverageGroups.Select(g=>g[0]))+
                    ". This synthetic test text checks lexical screening only, not semantic fidelity or approval. Independent review is required.":
                    Wire(c.ExpectedReady?new InterviewReply("The offline checklist will restore the list from localStorage after reload. Ready for your reviewable draft.",true):
                        new InterviewReply("Should checklist items persist after a page reload?",false,
                            new InterviewChoice("single",["Keep items after reload","Clear items on reload"])));
                var bad=c.Specification?"# Incomplete draft\n\nThis draft deliberately omits the required product decisions. It is long enough to satisfy the production text validator, but it does not describe the specified behavior. Owner review is still required.":
                    Wire(new InterviewReply("Ready to draft a document.",!c.ExpectedReady));
                var fake=new Phase5FakeMafFactory();fake.ScriptedReplies.Enqueue(good);
                var pass=await MeasureDiscoveryAsync(c,model,1,fake,null,CancellationToken.None);
                Check(pass.ContractAccepted&&pass.ScreeningPassed&&!pass.HostFallback&&pass.ClientCalls==1&&fake.NoTools&&
                    fake.Purposes.Single()==(c.Specification?MafAgentPurpose.Specification:MafAgentPurpose.Interview),"production call and screening");
                var weak=new Phase5FakeMafFactory();weak.ScriptedReplies.Enqueue(bad);
                var miss=await MeasureDiscoveryAsync(c,model,1,weak,null,CancellationToken.None);
                Check(miss.ContractAccepted&&!miss.ScreeningPassed&&miss.MissingCoverage.Length>0,"accepted but screening incomplete");
                var retry=new Phase5FakeMafFactory();retry.ScriptedReplies.Enqueue("{}");retry.ScriptedReplies.Enqueue(good);
                var t=await MeasureDiscoveryAsync(c,model,1,retry,null,CancellationToken.None);
                Check(t.ContractAccepted&&t.ScreeningPassed&&t.ClientCalls==2&&t.Rejections.Count==1,"bounded rejection recovery");
            }
            var absent=new Phase5FakeMafFactory();
            var noRun=await MeasureDiscoveryAsync(cases[0],model,1,absent,
                _=>Task.FromException<string>(new StoreFailure("LOCAL_MODEL_PROVENANCE_UNAVAILABLE")),CancellationToken.None);
            Check(noRun.ClientCalls==0&&noRun.Failure=="LOCAL_MODEL_PROVENANCE_UNAVAILABLE","missing digest blocks inference");
        }
        var unresolved=DiscoveryCases("interview")[0];
        var repeated=Wire(new InterviewReply(unresolved.History[0].Content,false,
            new InterviewChoice("single",["Personal use","Small team"])));
        var repeat=new Phase5FakeMafFactory();repeat.ScriptedReplies.Enqueue(repeated);repeat.ScriptedReplies.Enqueue(repeated);
        var fallback=await MeasureDiscoveryAsync(unresolved,model,1,repeat,null,CancellationToken.None);
        Check(fallback.ContractAccepted&&fallback.HostFallback&&!fallback.ScreeningPassed&&fallback.ClientCalls==2&&
            fallback.Rejections.Single().Category=="INTERVIEW_REPETITION","host fallback is not a successful model judgment");
        Console.WriteLine($"R3_DISCOVERY_HARNESS_MODEL_FREE_PASS | {checks} checks");
        return 0;
    }
    private static async Task<int> RunDiscoveryAsync(string[] args)
    {
        if(args.Length!=6||!LocalOllamaModelCatalog.ValidLocalName(args[1])||
            args[2] is not ("interview" or "specification")||!int.TryParse(args[3],out var repeats)||repeats is <1 or >10||
            !Regex.IsMatch(args[4],@"\A[0-9a-f]{40}\z"))throw new ArgumentException("Use discovery-live MODEL OPERATION REPEATS COMMIT REPORT_PATH.");
        var model=args[1];var operation=args[2];var commit=args[4];var path=Path.GetFullPath(args[5]);
        if(File.Exists(path))throw new IOException("Report already exists.");
        var cases=DiscoveryCases(operation);var results=new List<DiscoveryTrial>();var catalog=new LocalOllamaModelCatalog();
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=handler;var started=DateTimeOffset.UtcNow;
        void Save()
        {
            var digests=results.SelectMany(t=>new[]{t.DigestBefore,t.DigestAfter}).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var report=new{
                schemaVersion=1,operation=operation=="interview"?"ProductOwnerInterview":"ProductOwnerSpecification",
                suite="discovery-v1",role="ProductOwner",model,repositoryCommit=commit,
                startedUtc=started,updatedUtc=DateTimeOffset.UtcNow,
                fixtures=cases.Select(c=>new{c.Id,sha256=DiscoveryHash(c),c.Objective,c.History,c.ExpectedReady,c.CoverageGroups}),
                plannedTrials=cases.Length*repeats,completedTrials=results.Count,observedDigests=digests,
                eventualAccepted=results.Count(t=>t.ContractAccepted),firstPassAccepted=results.Count(t=>t.ContractAccepted&&t.Rejections.Count==0&&t.ClientCalls==1),
                screeningPassed=results.Count(t=>t.ScreeningPassed),hostFallbacks=results.Count(t=>t.HostFallback),
                clientCalls=results.Sum(t=>t.ClientCalls),cancelled=cancel.IsCancellationRequested,
                limitations=new[]{"Synthetic saved-history-shaped inputs; no actual persistence, skill admission, approval or execution.",
                    "Screening is lexical/structural, not a semantic oracle. Inspect all owner decisions, omissions, unsupported scope and actual question quality.",
                    "Repeated-question host fallback is counted separately from model success; parser also accepts certain plain-language questions.",
                    "Client calls are not confirmed HTTP sends; digest bracketing is not immutable inference attestation."},trials=results};
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllText(tmp,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));File.Move(tmp,path,true);}
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            Save();
            for(int i=1;i<=repeats&&!cancel.IsCancellationRequested;i++)
                foreach(var c in cases)
                {
                    if(cancel.IsCancellationRequested)break;
                    var t=await MeasureDiscoveryAsync(c,model,i,new LocalMafChatClientFactory(),
                        token=>catalog.ObserveExactDigestAsync(model,token),cancel.Token);
                    results.Add(t);Save();
                    Console.WriteLine($"{c.Id} trial {i}: accepted={t.ContractAccepted}; screening={t.ScreeningPassed}; fallback={t.HostFallback}; digestMatched={t.ProvenanceMatched}; calls={t.ClientCalls}; ms={t.ElapsedMs}; missing={string.Join(",",t.MissingCoverage)}; failure={t.Failure??"none"}");
                }
            Console.WriteLine($"R3_DISCOVERY_DIAGNOSTIC | {results.Count}/{cases.Length*repeats} trials recorded | report: {path}");
            return results.Count==cases.Length*repeats&&!cancel.IsCancellationRequested&&results.Select(t=>t.DigestBefore).Distinct(StringComparer.Ordinal).Count()==1&&
                results.All(t=>t.ProvenanceMatched&&t.ScreeningPassed&&!t.HostFallback&&t.Failure is null)?0:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
