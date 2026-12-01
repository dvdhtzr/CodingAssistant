using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Api;

internal static partial class R3RecheckQualification
{
    // Separate operation and report contract; no original finding, oracle,
    // or repair recommendation is included in the model's review input.
    private sealed record ReviewCase(string Id,QaReviewInput Input,bool Defective,int ExpectedLine,
        string DiagnosticFragment);
    private sealed record ReviewTrial(string FixtureId,string FixtureSha256,int TrialNumber,
        string? DigestBefore,string? DigestAfter,bool ProvenanceMatched,bool ContractAccepted,
        bool OracleCorrect,int ClientCalls,int AtlasObservations,long ElapsedMs,
        string? Failure,JsonElement? Assessment,IReadOnlyList<MafResponseRejection> Rejections,IReadOnlyList<LocalMafTransportObservation> Transport);

    private static ReviewCase[] ReviewCases(string role,string model)
        =>SelectFixtures(role,"diverse-v1").Select(f=>{
            var i=f.Input;
            var input=new QaReviewInput("Implement the specified pure function.",i.Specification,
                i.Plan,new DraftArchitectureReadiness("READY",true,i.Architecture.Sha256,[],i.Architecture.Choices),
                i.Candidate,i.After,[i.After],AgentModel:model);
            return new ReviewCase("file-review-"+f.Id,input,
                f.ExpectedOutcome=="StillPresent",f.ExpectedLine,f.RequiredEvidence);
        }).ToArray();

    // Avoid serializing callbacks or binding the model name into fixture identity.
    private static string ReviewHash(ReviewCase c)=>Hash(JsonSerializer.Serialize(new {
        c.Id,c.Input.Objective,c.Input.Specification,c.Input.Plan,c.Input.Architecture,
        c.Input.SourceRun,c.Input.File,c.Input.AllFiles,c.Defective,c.ExpectedLine,c.DiagnosticFragment
    }));

    private static bool JudgeLead(ReviewCase c,LeadFileAssessment a)
        =>!c.Defective
            ?a.Disposition=="Approved" && a.Findings.Count==0
            :a.Disposition=="ChangesRequested" && a.Findings.Any(f=>
                (f.Severity is "Major" or "Critical") && f.Path==c.Input.File.Path &&
                f.Line==c.ExpectedLine && f.Evidence.Contains(c.DiagnosticFragment,StringComparison.Ordinal));

    private static bool JudgeQa(ReviewCase c,QaFileAssessment a)
    {
        // Match the actual criterion, not just a finding count or free-form claim.
        // Apply the same read-only literal grounding used by the QA ledger.
        var grounded=QaAcceptanceProjection.Ground(c.Input.Plan,c.Input.File.Content,a);
        var criterion=QaAcceptanceProjection.Identify(c.Input.Plan).Single();
        return !c.Defective
            ?grounded.Findings.Count==0
            :grounded.Findings.Any(f=>(f.Severity is "Major" or "Critical") &&
                f.CriterionId==criterion.Id && f.Requirement==criterion.Requirement &&
                f.SourceExcerpt?.Contains(c.DiagnosticFragment,StringComparison.Ordinal)==true);
    }

    private static async Task<ReviewTrial> MeasureReviewAsync(ReviewCase c,string role,string model,int trial,
        IMafChatClientFactory factory,Func<CancellationToken,Task<string>>? observeDigest,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromMinutes(42));
        var token=timeout.Token;
        var clock=Stopwatch.StartNew();
        var counted=new CountingFactory(factory);
        var rejections=new List<MafResponseRejection>();
        string? before=null,after=null,failure=null;
        JsonElement? assessment=null;
        bool oracle=false;
        int observations=0;
        try
        {
            token.ThrowIfCancellationRequested();
            if(observeDigest is not null)before=await observeDigest(token);
            var input=c.Input with {OnAtlasInspection=_=>observations++};
            if(role=="LeadSoftwareEngineer")
            {
                var a=await new MafLeadSoftwareEngineer(counted).ReviewForQualificationAsync(input,rejections.Add,token);
                assessment=JsonSerializer.SerializeToElement(a);
                oracle=JudgeLead(c,a);
            }
            else
            {
                var a=await new MafQaEngineer(counted).ReviewForQualificationAsync(input,rejections.Add,token);
                assessment=JsonSerializer.SerializeToElement(a);
                oracle=JudgeQa(c,a);
            }
        }
        catch(StoreFailure e){failure=e.Code;}
        catch(OperationCanceledException){failure=owner.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";}
        catch(Exception e){failure="UNEXPECTED_"+e.GetType().Name;}
        if(observeDigest is not null && before is not null && !token.IsCancellationRequested)
        {
            try{after=await observeDigest(token);}
            catch(StoreFailure e){failure??=e.Code;}
            catch(OperationCanceledException){failure??=owner.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";}
            catch(Exception e){failure??="UNEXPECTED_"+e.GetType().Name;}
        }
        var matched=before is not null && before==after;
        if(observeDigest is not null && !matched)failure??="MODEL_DIGEST_UNCONFIRMED_OR_CHANGED";
        if(token.IsCancellationRequested)failure??=owner.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";
        return new(c.Id,ReviewHash(c),trial,before,after,matched,assessment is not null,oracle,
            counted.Calls,observations,clock.ElapsedMilliseconds,failure,assessment,rejections.AsReadOnly(),counted.Transport.ToArray());
    }

    private static async Task<int> FileReviewSelfTestAsync()
    {
        const string model="qwen3.5:9b";
        int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException("R3 file review self-test failed: "+label);
            checks++;
        }
        foreach(var role in new[]{"LeadSoftwareEngineer","QaEngineer"})
        {
            var cases=ReviewCases(role,model);
            Check(cases.Length==6 && cases.Count(x=>x.Defective)==3 &&
                cases.Select(ReviewHash).Distinct().Count()==6 &&
                cases.Select(ReviewHash).SequenceEqual(ReviewCases(role,"qwen3:4b").Select(ReviewHash)),
                "balanced stable fixtures independent of model tag");
            foreach(var c in cases)
            {
                var criterion=QaAcceptanceProjection.Identify(c.Input.Plan).Single();
                var leadFinding=new LeadFinding("Major","Correctness",c.Input.File.Path,c.ExpectedLine,
                    c.DiagnosticFragment,"The stated behavior is not satisfied.","Correct the condition in the assigned file.",
                    "Independently check the specified input domain.");
                var qaFinding=new QaFinding("Major",criterion.Requirement,
                    "The quoted source condition conflicts with the criterion.",
                    "Correct the condition and independently check the input domain.",
                    criterion.Id,c.DiagnosticFragment);
                var leadOk=new LeadFileAssessment("Approved","Static source matches the stated requirement.",[]);
                var leadBad=new LeadFileAssessment("ChangesRequested","Static source contains a relevant correctness concern.",[leadFinding]);
                var qaOk=new QaFileAssessment("Static source has no identified defect; not tested.",[],
                    ["Independently test the stated input domain."]);
                var qaBad=qaOk with {Findings=[qaFinding]};
                bool isLead=role=="LeadSoftwareEngineer";
                string good=isLead?JsonSerializer.Serialize(c.Defective?leadBad:leadOk):
                    JsonSerializer.Serialize(c.Defective?qaBad:qaOk);
                string wrong=isLead?JsonSerializer.Serialize(c.Defective?leadOk:leadBad):
                    JsonSerializer.Serialize(c.Defective?qaOk:qaBad);
                var fake=new Phase5FakeMafFactory();
                fake.ScriptedReplies.Enqueue(good);
                var pass=await MeasureReviewAsync(c,role,model,1,fake,null,CancellationToken.None);
                Check(pass.ContractAccepted && pass.OracleCorrect && pass.ClientCalls==1 && fake.NoTools &&
                    fake.Purposes.Single()==(isLead?MafAgentPurpose.LeadSoftwareEngineer:MafAgentPurpose.QaEngineer),
                    "production review and correct oracle: "+c.Id);
                var other=new Phase5FakeMafFactory();
                other.ScriptedReplies.Enqueue(wrong);
                var bad=await MeasureReviewAsync(c,role,model,1,other,null,CancellationToken.None);
                Check(bad.ContractAccepted && !bad.OracleCorrect,"accepted wrong judgment: "+c.Id);
                var retry=new Phase5FakeMafFactory();
                retry.ScriptedReplies.Enqueue("{}");
                retry.ScriptedReplies.Enqueue(good);
                var recovered=await MeasureReviewAsync(c,role,model,1,retry,null,CancellationToken.None);
                Check(recovered.OracleCorrect && recovered.ClientCalls==2 &&
                    recovered.Rejections.Count==1 && recovered.Rejections[0].Phase==MafResponsePhase.Parser,
                    "production retry recorded: "+c.Id);
            }
            var target=cases.First(c=>c.Defective);
            var missing=new Phase5FakeMafFactory();
            var noRun=await MeasureReviewAsync(target,role,model,1,missing,
                _=>Task.FromException<string>(new StoreFailure("LOCAL_MODEL_PROVENANCE_UNAVAILABLE")),CancellationToken.None);
            Check(noRun.ClientCalls==0 && noRun.Failure=="LOCAL_MODEL_PROVENANCE_UNAVAILABLE","missing digest blocks inference");
        }
        Console.WriteLine($"R3_FILE_REVIEW_HARNESS_MODEL_FREE_PASS | {checks} checks");
        return 0;
    }

    private static async Task<int> RunFileReviewAsync(string[] args)
    {
        if(args.Length!=6 || !LocalOllamaModelCatalog.ValidLocalName(args[1]) ||
            args[2] is not ("LeadSoftwareEngineer" or "QaEngineer") ||
            !int.TryParse(args[3],out var repeats) || repeats is <1 or >10 ||
            !Regex.IsMatch(args[4],@"\A[0-9a-f]{40}\z"))
            throw new ArgumentException("Use file-review-live MODEL ROLE REPEATS COMMIT REPORT_PATH.");
        var model=args[1];var role=args[2];var commit=args[4];var path=Path.GetFullPath(args[5]);
        if(File.Exists(path))throw new IOException("Report already exists.");
        var fixtures=ReviewCases(role,model);
        var results=new List<ReviewTrial>();
        var catalog=new LocalOllamaModelCatalog();
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=handler;
        var started=DateTimeOffset.UtcNow;
        void Save()
        {
            var digests=results.SelectMany(x=>new[]{x.DigestBefore,x.DigestAfter}).OfType<string>()
                .Distinct(StringComparer.Ordinal).ToArray();
            var report=new {
                schemaVersion=1,operation=role=="LeadSoftwareEngineer"?"IndependentLeadFileReview":"IndependentQaFileReview",
                suite="file-review-v1",role,model,repositoryCommit=commit,startedUtc=started,updatedUtc=DateTimeOffset.UtcNow,
                fixtures=fixtures.Select(c=>new {c.Id,sha256=ReviewHash(c),c.Defective,c.ExpectedLine,c.DiagnosticFragment}),
                plannedTrials=fixtures.Length*repeats,completedTrials=results.Count,observedDigests=digests,
                eventualAccepted=results.Count(x=>x.ContractAccepted),
                firstPassAccepted=results.Count(x=>x.ContractAccepted&&x.Rejections.Count==0),
                oracleCorrect=results.Count(x=>x.OracleCorrect),
                provenanceQualified=digests.Length==1?results.Count(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null):0,
                clientCalls=results.Sum(x=>x.ClientCalls),atlasObservations=results.Sum(x=>x.AtlasObservations),
                cancelled=cancel.IsCancellationRequested,
                limitations=new[]{
                    "Synthetic input, no database admission, owner approval, source execution or receipts.",
                    "Corrected fixtures require no findings; defective fixtures require a relevant Major/Critical finding with exact diagnostic fragment (and QA exact criterion binding). This strict bounded oracle is not a full semantic judgment. Inspect every assessment for unsupported conclusions and manual checks.",
                    "QA literal evidence grounding uses the existing ledger projection without persistence; no workflow admission.",
                    "Client calls are not HTTP sends or retry counts; read-only Atlas observations may add calls inside a response attempt.",
                    "Digest catalog bracketing is not immutable inference attestation. JSON mode; native schema capability not measured.",
                    "A report may omit an in-flight trial if abruptly terminated. No automatic assignment or qualification claim."},
                trials=results
            };
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(tmp,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
                File.Move(tmp,path,overwrite:true);
            }
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            Save();
            for(int i=1;i<=repeats&&!cancel.IsCancellationRequested;i++)
                foreach(var c in fixtures)
                {
                    if(cancel.IsCancellationRequested)break;
                    var t=await MeasureReviewAsync(c,role,model,i,new LocalMafChatClientFactory(),
                        token=>catalog.ObserveExactDigestAsync(model,token),cancel.Token);
                    results.Add(t);Save();
                    Console.WriteLine($"{c.Id} trial {i}: accepted={t.ContractAccepted}; oracle={t.OracleCorrect}; digestMatched={t.ProvenanceMatched}; calls={t.ClientCalls}; atlas={t.AtlasObservations}; ms={t.ElapsedMs}; failure={t.Failure??"none"}");
                }
            Console.WriteLine($"R3_FILE_REVIEW_DIAGNOSTIC | {results.Count}/{fixtures.Length*repeats} trials recorded | report: {path}");
            return results.Count==fixtures.Length*repeats && !cancel.IsCancellationRequested &&
                results.Select(x=>x.DigestBefore).Distinct(StringComparer.Ordinal).Count()==1 &&
                results.All(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null)?0:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
