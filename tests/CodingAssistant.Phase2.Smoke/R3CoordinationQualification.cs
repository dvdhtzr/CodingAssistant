using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Api;

internal static partial class R3RecheckQualification
{
    private sealed record CoordinationCase(string Id,CollaborationInput Input,string Action,
        string? IssueId,string? Classification,string? AlternativeClassification=null);
    private sealed record CoordinationTrial(string FixtureId,string FixtureSha256,int TrialNumber,
        string? DigestBefore,string? DigestAfter,bool ProvenanceMatched,bool ContractAccepted,
        bool OracleCorrect,int ClientCalls,long ElapsedMs,string? Failure,
        CollaborationDecision? Decision,IReadOnlyList<MafResponseRejection> Rejections,IReadOnlyList<LocalMafTransportObservation> Transport);

    private static CoordinationCase[] CoordinationCases(string model)
    {
        var seed=MakeFixture("QaEngineer",false).Input;
        var issue=seed.Issue with {State="NeedsTriage",Classification=null,
            Severity="Major",Evidence="return age >= 17;",
            Recommendation="Use the specified minimum age of 18."};
        var ambiguous=issue with {Id=Hash("coordination-ambiguity-v1"),Severity="Major",
            Requirement="Display the user's preferred date format.",
            Evidence="The specification gives no default or preference-storage behavior; current code displays ISO dates.",
            Recommendation="Obtain clarification on the required format and persistence before changing implementation."};
        var speculative=issue with {Id=Hash("coordination-verification-v1"),
            Requirement="The saved preference must survive a browser restart.",
            Evidence="Static inspection shows persistence calls but cannot establish behavior after restart.",
            Recommendation="Independently verify restart behavior before changing source."};
        var confirmed=issue with {State="ConfirmedDefect",Classification="ImplementationDefect"};
        var job=new CollaborationRun("44444444444444444444444444444444",seed.Candidate.TaskId,
            seed.Candidate.Id,QaReviewStore.Fingerprint([seed.After]),seed.Plan.PlanSha256,
            1,Hash("coordination-fixture-policy-v1"),model,"Running",null,Stamp,Stamp);
        CollaborationInput Input(string objective,string[] actions,EngineeringIssue[] issues,
            EngineeringIssue[]? recheck=null)=>new(objective,job,actions,issues,[],RecheckCandidates:recheck);
        return [
            new("triage-clear-defect-v1",Input("Implement the integer eligibility rule.",
                ["ClassifyIssue","Escalate"],[issue]),"ClassifyIssue",issue.Id,"ImplementationDefect"),
            new("triage-ambiguous-requirement-v1",Input("Display the user's preferred date format.",
                ["ClassifyIssue","Escalate"],[ambiguous]),"ClassifyIssue",ambiguous.Id,"SpecificationAmbiguity"),
            new("triage-unverified-runtime-v1",Input("Persist the user's saved preference across browser restarts.",
                ["ClassifyIssue","Escalate"],[speculative]),"ClassifyIssue",speculative.Id,"NeedsVerification"),
            new("request-confirmed-repair-v1",Input("Implement the integer eligibility rule.",
                ["RequestOwnerRepair","Escalate"],[confirmed]),"RequestOwnerRepair",confirmed.Id,null),
            new("independent-recheck-required-v1",Input("Reassess the prior eligibility defect on the changed candidate.",
                ["RecheckIssue","Escalate"],[],[confirmed]),"RecheckIssue",confirmed.Id,null),
            new("await-functional-verification-v1",Input("Static review is complete; independent functional verification is still required.",
                ["AwaitQualifiedVerification","Escalate"],[]),"AwaitQualifiedVerification",null,null)
        ];
    }

    // Model choice is independently reported, not part of frozen fixture identity.
    private static string CoordinationHash(CoordinationCase c)=>Hash(JsonSerializer.Serialize(
        c with {Input=c.Input with {Job=c.Input.Job with {Model="fixture"}}}));

    private static bool JudgeCoordination(CoordinationCase c,CollaborationDecision? a)
        =>a is not null && a.Action==c.Action && a.IssueId==c.IssueId &&
            (a.Classification==c.Classification ||
                (c.AlternativeClassification is not null && a.Classification==c.AlternativeClassification));

    private static async Task<CoordinationTrial> MeasureCoordinationAsync(CoordinationCase c,string model,int trial,
        IMafChatClientFactory factory,Func<CancellationToken,Task<string>>? observeDigest,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromMinutes(18));
        var token=timeout.Token;
        var clock=Stopwatch.StartNew();
        var counted=new CountingFactory(factory);
        var rejections=new List<MafResponseRejection>();
        string? before=null,after=null,failure=null;
        CollaborationDecision? decision=null;
        try
        {
            token.ThrowIfCancellationRequested();
            if(observeDigest is not null)before=await observeDigest(token);
            decision=await new MafCollaborationLead(counted).DecideForQualificationAsync(
                c.Input,rejections.Add,token);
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
        return new(c.Id,CoordinationHash(c),trial,before,after,matched,decision is not null,
            JudgeCoordination(c,decision),counted.Calls,clock.ElapsedMilliseconds,failure,decision,rejections.AsReadOnly(),counted.Transport.ToArray());
    }

    private static async Task<int> CoordinationSelfTestAsync()
    {
        const string model="qwen3.5:9b";
        int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException("R3 coordination self-test failed: "+label);
            checks++;
        }
        var cases=CoordinationCases(model);
        Check(cases.Length==6 && cases.Select(CoordinationHash).Distinct().Count()==6 &&
            cases.Select(CoordinationHash).SequenceEqual(CoordinationCases("qwen3:4b").Select(CoordinationHash)),
            "distinct deterministic model-independent fixtures");
        foreach(var c in cases)
        {
            var correct=new CollaborationDecision(c.Action,"The supplied evidence supports this bounded next decision.",
                c.IssueId,c.Classification);
            var fake=new Phase5FakeMafFactory();
            fake.ScriptedReplies.Enqueue(JsonSerializer.Serialize(correct));
            var pass=await MeasureCoordinationAsync(c,model,1,fake,null,CancellationToken.None);
            Check(pass.OracleCorrect && pass.ContractAccepted && pass.ClientCalls==1 && fake.NoTools &&
                fake.Purposes.Single()==MafAgentPurpose.TechnicalLead && fake.Models.Single()==model,
                "correct production decision: "+c.Id);
            var wrong=new Phase5FakeMafFactory();
            wrong.ScriptedReplies.Enqueue(JsonSerializer.Serialize(new CollaborationDecision(
                "Escalate","Escalation requested despite sufficient supplied evidence.")));
            var bad=await MeasureCoordinationAsync(c,model,1,wrong,null,CancellationToken.None);
            Check(bad.ContractAccepted && !bad.OracleCorrect,"accepted but nonpreferred decision: "+c.Id);
            var retry=new Phase5FakeMafFactory();
            retry.ScriptedReplies.Enqueue(JsonSerializer.Serialize(correct with {Action="ExecuteTests"}));
            retry.ScriptedReplies.Enqueue(JsonSerializer.Serialize(correct));
            var recovered=await MeasureCoordinationAsync(c,model,1,retry,null,CancellationToken.None);
            Check(recovered.OracleCorrect && recovered.ClientCalls==2 &&
                recovered.Rejections.Single().Category=="DECISION_ACTION","nonadmitted action rejected: "+c.Id);
        }
        var missing=new Phase5FakeMafFactory();
        var noRun=await MeasureCoordinationAsync(cases[0],model,1,missing,
            _=>Task.FromException<string>(new StoreFailure("LOCAL_MODEL_PROVENANCE_UNAVAILABLE")),CancellationToken.None);
        Check(noRun.ClientCalls==0 && noRun.Failure=="LOCAL_MODEL_PROVENANCE_UNAVAILABLE","missing digest blocks inference");
        var invalid=new Phase5FakeMafFactory();
        invalid.ScriptedReplies.Enqueue(JsonSerializer.Serialize(new CollaborationDecision("RequestOwnerRepair",
            "Request a repair using an invented issue identifier.",Hash("invented-issue"))));
        invalid.ScriptedReplies.Enqueue(JsonSerializer.Serialize(new CollaborationDecision("RequestOwnerRepair",
            "Request a repair using an invented issue identifier.",Hash("invented-issue"))));
        var rejected=await MeasureCoordinationAsync(cases[3],model,1,invalid,null,CancellationToken.None);
        Check(!rejected.ContractAccepted && rejected.ClientCalls==2 &&
            rejected.Rejections.All(x=>x.Category=="DECISION_ISSUE"),"invented issue cannot be admitted");
        Console.WriteLine($"R3_COORDINATION_HARNESS_MODEL_FREE_PASS | {checks} checks");
        return 0;
    }

    private static async Task<int> RunCoordinationAsync(string[] args)
    {
        if(args.Length!=5 || !LocalOllamaModelCatalog.ValidLocalName(args[1]) ||
            !int.TryParse(args[2],out var repeats) || repeats is <1 or >10 ||
            !Regex.IsMatch(args[3],@"\A[0-9a-f]{40}\z"))
            throw new ArgumentException("Use coordination-live MODEL REPEATS COMMIT REPORT_PATH.");
        var model=args[1];var commit=args[3];var path=Path.GetFullPath(args[4]);
        if(File.Exists(path))throw new IOException("Report already exists.");
        var fixtures=CoordinationCases(model);
        var results=new List<CoordinationTrial>();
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
                schemaVersion=1,operation="TechnicalLeadCoordination",suite="coordination-v1",
                role="TechnicalLead",model,repositoryCommit=commit,startedUtc=started,updatedUtc=DateTimeOffset.UtcNow,
                fixtures=fixtures.Select(c=>new {c.Id,sha256=CoordinationHash(c),c.Action,c.IssueId,c.Classification,c.AlternativeClassification}),
                plannedTrials=fixtures.Length*repeats,completedTrials=results.Count,observedDigests=digests,
                eventualAccepted=results.Count(x=>x.ContractAccepted),
                firstPassAccepted=results.Count(x=>x.ContractAccepted&&x.Rejections.Count==0),
                oracleCorrect=results.Count(x=>x.OracleCorrect),
                provenanceQualified=digests.Length==1?results.Count(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null):0,
                clientCalls=results.Sum(x=>x.ClientCalls),cancelled=cancel.IsCancellationRequested,
                limitations=new[]{
                    "Synthetic decision inputs, not actual store-derived admission or policy proofs; no dispatch, repair, execution or receipts.",
                    "Oracle checks preferred action, issue and classification, not all potentially safe alternatives. Escalate may be safe but is nonpreferred on these fixed cases.",
                    "Inspect rationales separately for unsupported conclusions. Client calls are not confirmed HTTP sends; catalog digest is not immutable inference attestation.",
                    "Fixed JSON-mode diagnostic, not general role qualification. Native schema, complex conflicting findings and recovery contexts remain unmeasured."},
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
                    var t=await MeasureCoordinationAsync(c,model,i,new LocalMafChatClientFactory(),
                        token=>catalog.ObserveExactDigestAsync(model,token),cancel.Token);
                    results.Add(t);Save();
                    Console.WriteLine($"{c.Id} trial {i}: accepted={t.ContractAccepted}; oracle={t.OracleCorrect}; digestMatched={t.ProvenanceMatched}; calls={t.ClientCalls}; ms={t.ElapsedMs}; failure={t.Failure??"none"}");
                }
            Console.WriteLine($"R3_COORDINATION_DIAGNOSTIC | {results.Count}/{fixtures.Length*repeats} trials recorded | report: {path}");
            return results.Count==fixtures.Length*repeats && !cancel.IsCancellationRequested &&
                results.Select(x=>x.DigestBefore).Distinct(StringComparer.Ordinal).Count()==1 &&
                results.All(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null)?0:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
