using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Api;

internal static partial class R3RecheckQualification
{
    private sealed record CauseCase(string Id,RootCauseInput Input,RootCauseAssessment Proposal,
        string InvestigationOutcome,string ReviewOutcome,string Path,int Line,string Fragment);
    private sealed record CauseTrial(string FixtureId,string FixtureSha256,int TrialNumber,
        string? DigestBefore,string? DigestAfter,bool ProvenanceMatched,bool ContractAccepted,
        bool OracleCorrect,int ClientCalls,long ElapsedMs,string? Failure,JsonElement? Assessment,
        IReadOnlyList<MafResponseRejection> Rejections,IReadOnlyList<LocalMafTransportObservation> Transport);

    private static CauseCase[] CauseCases(string model)
    {
        var seed=MakeFixture("QaEngineer",false).Input;
        CauseCase Make(string id,bool corrected,bool crossFile)
        {
            var threshold=corrected?18:17;
            var literal=threshold.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var text=crossFile?"import { minimumAge } from './threshold.js';\nexport function isEligible(age) {\n    return age >= minimumAge;\n}":
                "function isEligible(age) {\n    return age >= "+literal+";\n}";
            var caller=seed.After with {Content=text,Sha256=Hash(text)};
            var helperText="export const minimumAge = "+literal+";";
            var helper=caller with {Path="threshold.js",Purpose="Minimum integer age constant",
                Content=helperText,Sha256=Hash(helperText)};
            EngineeringSourceFile[] files=crossFile?[caller,helper]:[caller];
            var cause=crossFile?helper:caller;
            var line=crossFile?1:2;
            var fragment=crossFile?"minimumAge = "+literal:"age >= "+literal;
            var claimEvidence=crossFile?"return age >= minimumAge;":"return age >= 17;";
            // Prior claim is intentionally stale in the corrected case.
            var issueId=Hash("root-cause-"+id);
            var concern=new CollaborationStallFinding(issueId,"QaEngineer",caller.Path,Requirement,
                "Recurring claim: age 17 is accepted; prior evidence: "+claimEvidence,
                "Repair the eligibility comparison to enforce the approved minimum of 18.");
            var reference=new RepairFindingReference(caller.Path,0,"Major",Requirement,
                concern.Evidence,concern.Recommendation,"ImplementationDefect");
            var fingerprint=QaReviewStore.Fingerprint(files);
            var previousRun="22222222222222222222222222222222";
            var earlierRun="55555555555555555555555555555555";
            EngineeringSourceFile[] Earlier(int minimum,bool comment)
            {
                var oldText=crossFile?(comment?"// Earlier caller revision\n":"")+text:
                    (comment?"// Earlier caller revision\n":"")+"function isEligible(age) {\n    return age >= "+minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)+";\n}";
                var oldCaller=caller with {Content=oldText,Sha256=Hash(oldText)};
                var oldHelperText="export const minimumAge = "+minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)+";";
                return crossFile?[oldCaller,helper with {Content=oldHelperText,Sha256=Hash(oldHelperText)}]:[oldCaller];
            }
            var first=QaReviewStore.Fingerprint(Earlier(16,false));
            var second=QaReviewStore.Fingerprint(Earlier(17,true));
            RepairProgressAttempt[] attempts=[
                new("66666666666666666666666666666666",earlierRun,previousRun,
                    first,second,"Completed",[reference],"QaEngineer",false,true),
                new("77777777777777777777777777777777",previousRun,seed.Candidate.Id,
                    second,fingerprint,"Completed",[reference],"QaEngineer",false,true)];
            // Even when the source contradicts the recurring claim, retain
            // the synthetic review history: the agent must reassess the claim.
            var job=new CollaborationRun("44444444444444444444444444444444",seed.Candidate.TaskId,
                seed.Candidate.Id,fingerprint,seed.Plan.PlanSha256,1,Hash("root-cause-policy-v1"),
                model,"Running",null,Stamp,Stamp);
            string[] approved=[caller.Path];
            var history=Hash(JsonSerializer.Serialize(new {concerns=new[]{concern},attempts,scope=approved}));
            var input=new RootCauseInput(job,"Implement the integer eligibility rule.",Requirement,seed.Plan,
                files,[concern],attempts,approved,history);
            // Review uses a fixed proposal, never a previous model's output:
            // isolate the independent review capability from investigator errors.
            var proposal=new RootCauseAssessment([new(issueId,"CandidateCause",cause.Path,line,
                fragment,corrected?"The cited threshold incorrectly permits age 17.":
                    "The cited threshold permits age 17 although the required minimum is 18.",
                "Set the minimum integer age to 18 at the cited cause.")]);
            return new(id,input,proposal,corrected?"ContradictedClaim":"CandidateCause",
                corrected?"Disputed":"Supported",cause.Path,line,fragment);
        }
        return [Make("direct-threshold-defect-v1",false,false),
            Make("cross-file-threshold-defect-v1",false,true),
            Make("cross-file-stale-claim-v1",true,true)];
    }

    private static string CauseHash(CauseCase c)=>Hash(JsonSerializer.Serialize(
        c with {Input=c.Input with {Job=c.Input.Job with {Model="fixture"}}}));
    private static bool JudgeCause(CauseCase c,RootCauseAssessment a)
        =>a.Findings.Count==1 && a.Findings[0] is var f && f.IssueId==c.Input.Concerns.Single().Id &&
            f.Outcome==c.InvestigationOutcome && f.CausePath==c.Path && f.Line==c.Line &&
            f.Evidence?.Contains(c.Fragment,StringComparison.Ordinal)==true;
    private static bool JudgeCauseReview(CauseCase c,RootCauseReviewAssessment a)
        =>a.Findings.Count==1 && a.Findings[0] is var f && f.IssueId==c.Input.Concerns.Single().Id &&
            f.Outcome==c.ReviewOutcome && f.Path==c.Path && f.Line==c.Line &&
            f.Evidence?.Contains(c.Fragment,StringComparison.Ordinal)==true;

    private static async Task<CauseTrial> MeasureCauseAsync(CauseCase c,string role,string model,int trial,
        IMafChatClientFactory factory,Func<CancellationToken,Task<string>>? observeDigest,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromMinutes(26));
        var token=timeout.Token;
        var clock=Stopwatch.StartNew();
        var counted=new CountingFactory(factory);
        var rejections=new List<MafResponseRejection>();
        string? before=null,after=null,failure=null;
        JsonElement? assessment=null;
        bool oracle=false;
        try
        {
            token.ThrowIfCancellationRequested();
            if(observeDigest is not null)before=await observeDigest(token);
            if(role=="TechnicalLead")
            {
                var a=await new MafRootCauseInvestigator(counted).InvestigateForQualificationAsync(c.Input,rejections.Add,token);
                assessment=JsonSerializer.SerializeToElement(a);
                oracle=JudgeCause(c,a);
            }
            else
            {
                var a=await new MafRootCauseReviewer(counted).ReviewForQualificationAsync(c.Input,c.Proposal,model,rejections.Add,token);
                assessment=JsonSerializer.SerializeToElement(a);
                oracle=JudgeCauseReview(c,a);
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
        if(observeDigest is not null&&!matched)failure??="MODEL_DIGEST_UNCONFIRMED_OR_CHANGED";
        if(token.IsCancellationRequested)failure??=owner.IsCancellationRequested?"CANCELLED":"TRIAL_TIMEOUT";
        return new(c.Id,CauseHash(c),trial,before,after,matched,assessment is not null,
            oracle,counted.Calls,clock.ElapsedMilliseconds,failure,assessment,rejections.AsReadOnly(),counted.Transport.ToArray());
    }

    private static async Task<int> RootCauseSelfTestAsync()
    {
        const string model="qwen3.5:9b";
        int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException("R3 root cause self-test failed: "+label);
            checks++;
        }
        var cases=CauseCases(model);
        Check(cases.Length==3 && cases.Select(CauseHash).Distinct().Count()==3 &&
            cases.Select(CauseHash).SequenceEqual(CauseCases("qwen3:4b").Select(CauseHash)),
            "frozen model-independent fixtures");
        Check(cases.All(c=>QaReviewStore.Fingerprint(c.Input.Files)==c.Input.Job.SourceSha256 &&
            c.Input.Attempts.Count==2 && c.Input.Attempts[1].CandidateSourceSha256==c.Input.Job.SourceSha256 &&
            c.Input.Attempts[0].CandidateSourceSha256==c.Input.Attempts[1].OriginalSourceSha256 &&
            RepairProgressStore.Evaluate(c.Input.Job.RunId,c.Input.Attempts,[c.Input.Concerns.Single().Id]).Reason=="RECURRING_UNRESOLVED_FINDING"),
            "coherent synthetic history and current fingerprint");
        foreach(var role in new[]{"TechnicalLead","LeadSoftwareEngineer"})
        {
            foreach(var c in cases)
            {
                var id=c.Input.Concerns.Single().Id;
                var correct=new RootCauseAssessment([new(id,c.InvestigationOutcome,c.Path,c.Line,c.Fragment,
                    "The cited threshold determines the behavior for integer age 17.",
                    c.InvestigationOutcome=="CandidateCause"?"Set the cited threshold to the required minimum of 18.":null)]);
                var correctReview=new RootCauseReviewAssessment([new(id,c.ReviewOutcome,c.Path,c.Line,c.Fragment,
                    "The cited source determines whether the proposal is supported.")]);
                var wrong=new RootCauseAssessment([new(id,"InsufficientEvidence",null,null,null,
                    "The supplied source does not establish the recurring behavior.",null)]);
                var wrongReview=new RootCauseReviewAssessment([new(id,"InsufficientEvidence",null,null,null,
                    "The supplied source does not establish the proposed cause.")]);
                bool investigator=role=="TechnicalLead";
                var good=investigator?JsonSerializer.Serialize(correct):JsonSerializer.Serialize(correctReview);
                var bad=investigator?JsonSerializer.Serialize(wrong):JsonSerializer.Serialize(wrongReview);
                var fake=new Phase5FakeMafFactory();fake.ScriptedReplies.Enqueue(good);
                var pass=await MeasureCauseAsync(c,role,model,1,fake,null,CancellationToken.None);
                Check(pass.ContractAccepted && pass.OracleCorrect && pass.ClientCalls==1 && fake.NoTools &&
                    fake.Purposes.Single()==(investigator?MafAgentPurpose.TechnicalLead:MafAgentPurpose.LeadSoftwareEngineer),
                    "actual production core and preferred judgment: "+c.Id);
                var other=new Phase5FakeMafFactory();other.ScriptedReplies.Enqueue(bad);
                var miss=await MeasureCauseAsync(c,role,model,1,other,null,CancellationToken.None);
                Check(miss.ContractAccepted && !miss.OracleCorrect,"accepted but nonpreferred assessment: "+c.Id);
                var retry=new Phase5FakeMafFactory();
                retry.ScriptedReplies.Enqueue(investigator?JsonSerializer.Serialize(new RootCauseAssessment([
                    correct.Findings[0] with {Evidence="invented source"}])):
                    JsonSerializer.Serialize(new RootCauseReviewAssessment([correctReview.Findings[0] with {Evidence="invented source"}])));
                retry.ScriptedReplies.Enqueue(good);
                var recovered=await MeasureCauseAsync(c,role,model,1,retry,null,CancellationToken.None);
                Check(recovered.OracleCorrect && recovered.ClientCalls==2 &&
                    recovered.Rejections.Count==1 && recovered.Rejections[0].Phase==MafResponsePhase.Parser,
                    "invented evidence rejected and corrected: "+c.Id);
            }
            var missing=new Phase5FakeMafFactory();
            var noRun=await MeasureCauseAsync(cases[0],role,model,1,missing,
                _=>Task.FromException<string>(new StoreFailure("LOCAL_MODEL_PROVENANCE_UNAVAILABLE")),CancellationToken.None);
            Check(noRun.ClientCalls==0 && noRun.Failure=="LOCAL_MODEL_PROVENANCE_UNAVAILABLE","missing digest blocks inference");
        }
        Console.WriteLine($"R3_ROOT_CAUSE_HARNESS_MODEL_FREE_PASS | {checks} checks");
        return 0;
    }

    private static async Task<int> RunRootCauseAsync(string[] args)
    {
        if(args.Length!=6 || !LocalOllamaModelCatalog.ValidLocalName(args[1]) ||
            args[2] is not ("TechnicalLead" or "LeadSoftwareEngineer") ||
            !int.TryParse(args[3],out var repeats) || repeats is <1 or >10 ||
            !Regex.IsMatch(args[4],@"\A[0-9a-f]{40}\z"))
            throw new ArgumentException("Use root-cause-live MODEL ROLE REPEATS COMMIT REPORT_PATH.");
        var model=args[1];var role=args[2];var commit=args[4];var path=Path.GetFullPath(args[5]);
        if(File.Exists(path))throw new IOException("Report already exists.");
        var fixtures=CauseCases(model);
        var results=new List<CauseTrial>();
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
                schemaVersion=1,operation=role=="TechnicalLead"?"RootCauseInvestigation":"RootCauseIndependentReview",
                suite="root-cause-v1",role,model,repositoryCommit=commit,startedUtc=started,updatedUtc=DateTimeOffset.UtcNow,
                fixtures=fixtures.Select(c=>new {c.Id,sha256=CauseHash(c),c.InvestigationOutcome,c.ReviewOutcome,
                    c.Path,c.Line,c.Fragment,proposal=role=="LeadSoftwareEngineer"?c.Proposal:null}),
                plannedTrials=fixtures.Length*repeats,completedTrials=results.Count,observedDigests=digests,
                eventualAccepted=results.Count(x=>x.ContractAccepted),
                firstPassAccepted=results.Count(x=>x.ContractAccepted&&x.Rejections.Count==0),
                oracleCorrect=results.Count(x=>x.OracleCorrect),
                provenanceQualified=digests.Length==1?results.Count(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null):0,
                clientCalls=results.Sum(x=>x.ClientCalls),cancelled=cancel.IsCancellationRequested,
                limitations=new[]{
                    "Synthetic source and recurring review history; no store admission, repair authorization, execution or receipts.",
                    "Initial investigation and independent review only; refinement and multi-issue cases remain unmeasured.",
                    "Independent review receives a fixed proposal, not an investigator's model-generated response.",
                    "Strict oracle requires preferred outcome and exact causal evidence; inspect rationales and strategies separately.",
                    "Client calls are not confirmed HTTP sends; digest bracketing is not immutable inference attestation."},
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
                    var t=await MeasureCauseAsync(c,role,model,i,new LocalMafChatClientFactory(),
                        token=>catalog.ObserveExactDigestAsync(model,token),cancel.Token);
                    results.Add(t);Save();
                    Console.WriteLine($"{c.Id} trial {i}: accepted={t.ContractAccepted}; oracle={t.OracleCorrect}; digestMatched={t.ProvenanceMatched}; calls={t.ClientCalls}; ms={t.ElapsedMs}; failure={t.Failure??"none"}");
                }
            Console.WriteLine($"R3_ROOT_CAUSE_DIAGNOSTIC | {results.Count}/{fixtures.Length*repeats} trials recorded | report: {path}");
            return results.Count==fixtures.Length*repeats && !cancel.IsCancellationRequested &&
                results.Select(x=>x.DigestBefore).Distinct(StringComparer.Ordinal).Count()==1 &&
                results.All(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null)?0:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
