using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Api;

internal static partial class R3RecheckQualification
{
    private sealed record PlanningCase(string Id,string Objective,string Specification,
        DraftArchitectureReadiness Architecture,string? Topic,string[] CoverageTerms);
    private sealed record PlanningTrial(string FixtureId,string FixtureSha256,int TrialNumber,
        string? DigestBefore,string? DigestAfter,bool ProvenanceMatched,bool ContractAccepted,
        bool ScreeningPassed,string[] MissingCoverage,int ClientCalls,long ElapsedMs,string? Failure,
        JsonElement? Assessment,IReadOnlyList<MafResponseRejection> Rejections,IReadOnlyList<LocalMafTransportObservation> Transport);
    private static readonly JsonSerializerOptions PlanningWire=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    private static PlanningCase[] PlanningCases(string operation)
    {
        const string list="Create an offline personal checklist using only plain HTML, CSS and JavaScript. No frameworks, backend, account, network requests or external dependencies. A user can add a nonblank item, delete an item and reload the page with the list restored from localStorage. Empty input must be rejected. Use root index.html.";
        const string converter="Create an offline Celsius/Fahrenheit converter using only plain HTML, CSS and JavaScript. No frameworks, backend, storage, accounts or network requests. Convert both directions, reject empty or nonnumeric input, display a result, and support resetting the form. Use root index.html.";
        DraftArchitectureReadiness Ready(string key)=>new("READY",true,Hash("planning-architecture-v1:"+key),[],
            [new("technology-stack",1,Hash("plain-static-web"),"plain-web","Plain HTML CSS JavaScript",
                "Offline browser-only application","No external dependencies","static-web"),
             new("architecture-style",1,Hash("small-modules"),"small-modules","Small browser modules",
                "Separate presentation and deterministic logic","No service or server layers",null)]);
        var first=new PlanningCase("checklist-plan-v1","Offline checklist",list,Ready("list"),null,
            ["add","delete","localstorage","reload","empty"]);
        var second=new PlanningCase("converter-plan-v1","Offline temperature converter",converter,Ready("converter"),null,
            ["celsius","fahrenheit","reset","empty","nonnumeric"]);
        // Architect has only the objective and specification, not the synthetic
        // selected architecture or the screening terms.
        return operation=="plan"?[first,second]:
            [first with {Id="checklist-stack-v1",Topic="technology-stack",CoverageTerms=[]},
             first with {Id="checklist-style-v1",Topic="architecture-style",CoverageTerms=[]}];
    }
    private static string PlanningHash(PlanningCase c)=>Hash(JsonSerializer.Serialize(c));
    private static (bool Passed,string[] Missing) ScreenPlan(PlanningCase c,ImplementationOutline outline)
    {
        var text=string.Join("\n",outline.Tasks.SelectMany(t=>new[]{t.Title,t.Description}.Concat(t.AcceptanceCriteria)));
        var missing=c.CoverageTerms.Where(t=>!text.Contains(t,StringComparison.OrdinalIgnoreCase)).ToList();
        if(outline.Tasks.Count is <2 or >7)missing.Add("task-count-2-to-7");
        if(outline.Tasks.Any(t=>t.AcceptanceCriteria.Count>5))missing.Add("criteria-count-1-to-5");
        return (missing.Count==0,missing.ToArray());
    }
    private static (bool Passed,string[] Missing) ScreenArchitecture(PlanningCase c,ArchitectureRecommendation a)
    {
        // Parser acceptance alone does not validate unique IDs or recommendation
        // membership. This is a read-only screening subset, NOT store admission.
        var missing=new List<string>();
        bool Text(string? x,int max)=>x is not null && x.Trim().Length>=2 && x.Trim().Length<=max &&
            !x.Any(ch=>char.IsControl(ch)&&ch is not ('\r' or '\n' or '\t'));
        bool Id(string? x)=>x is not null && Regex.IsMatch(x,@"\A[a-z0-9][a-z0-9-]{1,47}\z");
        if(!Id(a.RecommendedOptionId)||!Text(a.Rationale,2000))missing.Add("recommendation-text");
        if(a.Options.Count is <2 or >4 || a.Options.Any(o=>!Id(o.Id)||!Text(o.Label,100)||
            !Text(o.Benefit,500)||!Text(o.Tradeoff,500)))missing.Add("option-shape");
        if(a.Options.Select(o=>o.Id).Distinct(StringComparer.Ordinal).Count()!=a.Options.Count)
            missing.Add("duplicate-option");
        var selected=a.Options.FirstOrDefault(o=>o.Id==a.RecommendedOptionId);
        if(selected is null)missing.Add("recommended-option-missing");
        if(c.Topic=="technology-stack")
        {
            if(selected?.RuntimeProfileId!="static-web")missing.Add("preferred-static-web-profile");
            if(a.Options.Any(o=>o.RuntimeProfileId is not (null or "static-web")))missing.Add("unexpected-profile");
        }
        else if(a.Options.Any(o=>o.RuntimeProfileId is not null))missing.Add("style-profile-not-null");
        return (missing.Count==0,missing.ToArray());
    }
    private static async Task<PlanningTrial> MeasurePlanningAsync(PlanningCase c,string model,int trial,
        IMafChatClientFactory factory,Func<CancellationToken,Task<string>>? digest,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromMinutes(26));
        var token=timeout.Token;
        var clock=Stopwatch.StartNew();
        var counted=new CountingFactory(factory);
        var rejections=new List<MafResponseRejection>();
        string? before=null,after=null,failure=null;
        JsonElement? assessment=null;
        (bool Passed,string[] Missing) screen=(false,[]);
        try
        {
            token.ThrowIfCancellationRequested();
            if(digest is not null)before=await digest(token);
            var team=new MafAgentTeam(counted);
            if(c.Topic is null)
            {
                var outline=await team.PlanForQualificationAsync(c.Objective,c.Specification,c.Architecture,
                    model,rejections.Add,token);
                assessment=JsonSerializer.SerializeToElement(outline);
                screen=ScreenPlan(c,outline);
            }
            else
            {
                var a=await team.RecommendForQualificationAsync(c.Objective,c.Specification,model,c.Topic,
                    rejections.Add,token);
                assessment=JsonSerializer.SerializeToElement(a);
                screen=ScreenArchitecture(c,a);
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
        var matched=before is not null && before==after;
        if(digest is not null&&!matched)failure??="MODEL_DIGEST_UNCONFIRMED_OR_CHANGED";
        if(token.IsCancellationRequested)failure??=owner.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";
        return new(c.Id,PlanningHash(c),trial,before,after,matched,assessment is not null,screen.Passed,
            screen.Missing,counted.Calls,clock.ElapsedMilliseconds,failure,assessment,rejections.AsReadOnly(),counted.Transport.ToArray());
    }
    private static async Task<int> PlanningSelfTestAsync()
    {
        const string model="qwen3.5:9b";
        int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException("R3 planning self-test failed: "+label);
            checks++;
        }
        foreach(var operation in new[]{"plan","architecture"})
        {
            var cases=PlanningCases(operation);
            Check(cases.Length==2 && cases.Select(PlanningHash).Distinct().Count()==2 &&
                cases.Select(PlanningHash).SequenceEqual(PlanningCases(operation).Select(PlanningHash)),"stable fixtures");
            foreach(var c in cases)
            {
                var goodPlan=new ImplementationOutline("Create a minimal offline application using the approved browser stack.",
                    [new("entry","Create browser entry","Create index.html and the initial form.",[],["Browser entry contains the required form."]),
                     new("logic","Implement application behavior","Implement "+string.Join(", ",c.CoverageTerms)+" in browser source.",
                         ["entry"],["The assigned behaviors are independently observable."])],
                    ["Independently verify each specified valid and invalid input."],[]);
                var badPlan=goodPlan with {Tasks=[goodPlan.Tasks[0],goodPlan.Tasks[1] with {Description="Implement the remaining browser behavior."}]};
                var goodArch=new ArchitectureRecommendation("small-first","Prefer a small local application without network dependencies.",
                    [new("small-first","Simple browser modules","Low complexity for offline behavior","Manual organization",
                        c.Topic=="technology-stack"?"static-web":null),
                     new("small-second","Separate logic and view","Improved separation of responsibilities","More files",
                        c.Topic=="technology-stack"?"static-web":null)]);
                var badArch=goodArch with {RecommendedOptionId="missing-option"};
                string good=c.Topic is null?JsonSerializer.Serialize(goodPlan,PlanningWire):JsonSerializer.Serialize(goodArch,PlanningWire);
                string bad=c.Topic is null?JsonSerializer.Serialize(badPlan,PlanningWire):JsonSerializer.Serialize(badArch,PlanningWire);
                var fake=new Phase5FakeMafFactory();fake.ScriptedReplies.Enqueue(good);
                var pass=await MeasurePlanningAsync(c,model,1,fake,null,CancellationToken.None);
                Check(pass.ContractAccepted&&pass.ScreeningPassed&&pass.ClientCalls==1&&fake.NoTools&&
                    fake.Purposes.Single()==(c.Topic is null?MafAgentPurpose.TechnicalLead:MafAgentPurpose.Architecture),"production call and screening");
                var weak=new Phase5FakeMafFactory();weak.ScriptedReplies.Enqueue(bad);
                var miss=await MeasurePlanningAsync(c,model,1,weak,null,CancellationToken.None);
                Check(miss.ContractAccepted&&!miss.ScreeningPassed&&miss.MissingCoverage.Length>0,"accepted but screening incomplete");
                var retry=new Phase5FakeMafFactory();retry.ScriptedReplies.Enqueue("{}");retry.ScriptedReplies.Enqueue(good);
                var t=await MeasurePlanningAsync(c,model,1,retry,null,CancellationToken.None);
                Check(c.Topic is null?t.ContractAccepted&&t.ScreeningPassed&&t.ClientCalls==2&&t.Rejections.Count==1:
                    !t.ContractAccepted&&t.ClientCalls==1&&t.Failure=="MODEL_OUTPUT_REJECTED","preserve existing retry policy");
            }
            var missing=new Phase5FakeMafFactory();
            var noRun=await MeasurePlanningAsync(cases[0],model,1,missing,
                _=>Task.FromException<string>(new StoreFailure("LOCAL_MODEL_PROVENANCE_UNAVAILABLE")),CancellationToken.None);
            Check(noRun.ClientCalls==0&&noRun.Failure=="LOCAL_MODEL_PROVENANCE_UNAVAILABLE","missing digest blocks inference");
        }
        Console.WriteLine($"R3_PLANNING_HARNESS_MODEL_FREE_PASS | {checks} checks");
        return 0;
    }
    private static async Task<int> RunPlanningAsync(string[] args)
    {
        if(args.Length!=6||!LocalOllamaModelCatalog.ValidLocalName(args[1])||
            args[2] is not ("plan" or "architecture")||!int.TryParse(args[3],out var repeats)||repeats is <1 or >10||
            !Regex.IsMatch(args[4],@"\A[0-9a-f]{40}\z"))throw new ArgumentException("Use planning-live MODEL OPERATION REPEATS COMMIT REPORT_PATH.");
        var model=args[1];var operation=args[2];var commit=args[4];var path=Path.GetFullPath(args[5]);
        if(File.Exists(path))throw new IOException("Report already exists.");
        var cases=PlanningCases(operation);
        var results=new List<PlanningTrial>();var catalog=new LocalOllamaModelCatalog();
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=handler;var started=DateTimeOffset.UtcNow;
        void Save()
        {
            var digests=results.SelectMany(t=>new[]{t.DigestBefore,t.DigestAfter}).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var report=new{
                schemaVersion=1,operation=operation=="plan"?"TechnicalLeadImplementationPlan":"SolutionArchitectRecommendation",
                suite="planning-v1",role=operation=="plan"?"TechnicalLead":"SolutionArchitect",model,repositoryCommit=commit,
                startedUtc=started,updatedUtc=DateTimeOffset.UtcNow,
                fixtures=cases.Select(c=>new{c.Id,sha256=PlanningHash(c),c.Objective,c.Specification,c.Topic,c.CoverageTerms}),
                plannedTrials=cases.Length*repeats,completedTrials=results.Count,observedDigests=digests,
                eventualAccepted=results.Count(t=>t.ContractAccepted),firstPassAccepted=results.Count(t=>t.ContractAccepted&&t.Rejections.Count==0),
                screeningPassed=results.Count(t=>t.ScreeningPassed),clientCalls=results.Sum(t=>t.ClientCalls),cancelled=cancel.IsCancellationRequested,
                limitations=new[]{"Synthetic approved-shaped inputs; no actual approval, persistence, execution or receipts.",
                    "Screening is lexical/structural, not an oracle for plan quality or architecture suitability. Manual review required.",
                    "Architecture check is a read-only subset of proposal constraints; no proposal store call or skill admission.",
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
                    var t=await MeasurePlanningAsync(c,model,i,new LocalMafChatClientFactory(),
                        token=>catalog.ObserveExactDigestAsync(model,token),cancel.Token);
                    results.Add(t);Save();
                    Console.WriteLine($"{c.Id} trial {i}: accepted={t.ContractAccepted}; screening={t.ScreeningPassed}; digestMatched={t.ProvenanceMatched}; calls={t.ClientCalls}; ms={t.ElapsedMs}; missing={string.Join(",",t.MissingCoverage)}; failure={t.Failure??"none"}");
                }
            Console.WriteLine($"R3_PLANNING_DIAGNOSTIC | {results.Count}/{cases.Length*repeats} trials recorded | report: {path}");
            return results.Count==cases.Length*repeats&&!cancel.IsCancellationRequested&&results.Select(t=>t.DigestBefore).Distinct(StringComparer.Ordinal).Count()==1&&
                results.All(t=>t.ProvenanceMatched&&t.ScreeningPassed&&t.Failure is null)?0:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
