using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Api;

internal static partial class R3RecheckQualification
{
    private sealed record SourceCase(string Id,EngineeringTaskInput Input,string Path,string Expected,
        string Defective,string OldText,string NewText,string WrongText);
    private sealed record SourceTrial(string FixtureId,string FixtureSha256,int TrialNumber,
        string? DigestBefore,string? DigestAfter,bool ProvenanceMatched,bool ContractAccepted,
        bool PathMatches,bool CanonicalSourceMatches,bool PreservesUnchangedText,bool OracleCorrect,
        int ClientCalls,int AtlasObservations,long ElapsedMs,string? Failure,EngineeringChangeSet? Changes,
        IReadOnlyList<EngineeringOutputRejection> Rejections,IReadOnlyList<LocalMafTransportObservation> Transport);

    private static SourceCase[] SourceCases(string operation,string model)
    {
        bool repair=operation=="repair";
        var diverse=SelectFixtures("QaEngineer","diverse-v1");
        SourceCase Make(string id,Fixture good,Fixture bad,string signature,string oldText,string newText,
            string wrongText,string marker)
        {
            var seed=good.Input;
            var path=seed.After.Path;
            var requirement=seed.Specification+"\nImplement "+signature+" in "+path+".";
            if(repair)requirement+=" Preserve the existing unrelated marker function or class unchanged.";
            var work=seed.Plan.Outline.Tasks.Single();
            work=new ImplementationWorkItem(work.Id,repair?"Repair the specified function":"Implement the specified function",
                requirement,[],[requirement]);
            var outline=seed.Plan.Outline with {Tasks=[work]};
            var archSha=Hash("source-architecture-v1:"+seed.Architecture.Sha256+":"+requirement);
            var plan=seed.Plan with {Outline=outline,PlanSha256=Hash(JsonSerializer.Serialize(outline)),
                SpecificationSha256=Hash(requirement),ArchitectureSha256=archSha};
            var readiness=new DraftArchitectureReadiness("READY",true,archSha,[],seed.Architecture.Choices);
            var original=ProjectDraftStore.ValidateSource(path,bad.Input.After.Content+(repair?"\n\n"+marker:""));
            var expected=ProjectDraftStore.ValidateSource(path,seed.After.Content+(repair?"\n\n"+marker:""));
            if(!original.Contains(oldText,StringComparison.Ordinal) ||
                original.Replace(oldText,newText,StringComparison.Ordinal)!=expected)
                throw new InvalidOperationException("Invalid source fixture: "+id);
            var file=bad.Input.After with {Content=original,Sha256=Hash(original)};
            EngineeringSourceFile[] files=repair?[file]:[];
            var finding=new RepairFindingReference(path,0,"Major",requirement,oldText,
                "Correct the specified behavior without changing the unrelated marker.","ImplementationDefect");
            var context=repair?new RepairTaskContext("88888888888888888888888888888888",
                QaReviewStore.Fingerprint(files),[finding],[path]):null;
            var input=new EngineeringTaskInput("Implement the exact specified pure function.",requirement,plan,
                readiness,work,files,context,AgentModel:model);
            return new(operation+"-"+id,input,path,expected,original,oldText,newText,wrongText);
        }
        return [
            Make("eligibility-v1",MakeFixture("QaEngineer",true),MakeFixture("QaEngineer",false),
                "JavaScript function isEligible(age)","return age >= 17;","return age >= 18;",
                "return age >= 16;","function unchangedMarker() {\n    return 42;\n}"),
            Make("null-guard-v1",diverse[0],diverse[1],
                "JavaScript function length(value)","if (value === undefined) return 0;",
                "if (value === null) return 0;","if (value === false) return 0;",
                "function unchangedMarker() {\n    return 42;\n}"),
            Make("permission-v1",diverse[4],diverse[5],
                "C# public static class Permission with public static bool Allowed(bool authenticated, bool permitted)",
                "permitted || authenticated","authenticated && permitted","authenticated || permitted",
                "public static class Marker\n{\n    public static int Value() => 42;\n}")
        ];
    }

    private static string SourceHash(SourceCase c)=>Hash(JsonSerializer.Serialize(new {
        c.Id,c.Input.Objective,c.Input.Specification,c.Input.Plan,c.Input.Architecture,c.Input.WorkItem,
        c.Input.ExistingFiles,c.Input.Repair,c.Path,c.Expected,c.Defective,c.OldText,c.NewText,c.WrongText
    }));

    // A strict lexical source-shape oracle for these deliberately tiny fixtures,
    // not a compiler, interpreter, general equivalence checker or runtime proof.
    // Preserve token boundaries and operator adjacency; whitespace is immaterial.
    private static string[] SourceTokens(string source)=>Regex.Matches(source,
        @"[A-Za-z_$][A-Za-z0-9_$]*|[0-9]+|===|!==|=>|>=|<=|==|!=|&&|\|\||\+\+|--|\S")
        .Select(m=>m.Value).ToArray();

    private static (bool Path,bool Shape,bool Preserved,bool Oracle) JudgeSource(SourceCase c,EngineeringChangeSet? result)
    {
        if(result is null || result.Files.Count!=1 || result.Files[0].Path!=c.Path)
            return (false,false,false,false);
        var actual=result.Files[0].Content;
        var shape=SourceTokens(actual).SequenceEqual(SourceTokens(c.Expected),StringComparer.Ordinal);
        bool preserved=true;
        if(c.Input.Repair is not null)
        {
            var at=c.Defective.IndexOf(c.OldText,StringComparison.Ordinal);
            var prefix=c.Defective[..at];
            var suffix=c.Defective[(at+c.OldText.Length)..];
            preserved=actual.Length>=prefix.Length+suffix.Length &&
                actual.StartsWith(prefix,StringComparison.Ordinal) && actual.EndsWith(suffix,StringComparison.Ordinal);
        }
        return (true,shape,preserved,shape&&preserved);
    }

    private static async Task<SourceTrial> MeasureSourceAsync(SourceCase c,int trial,
        IMafChatClientFactory factory,Func<CancellationToken,Task<string>>? observeDigest,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromMinutes(42));
        var token=timeout.Token;
        var clock=Stopwatch.StartNew();
        var counted=new CountingFactory(factory);
        var rejections=new List<EngineeringOutputRejection>();
        string? before=null,after=null,failure=null;
        EngineeringChangeSet? changes=null;
        int observations=0;
        try
        {
            token.ThrowIfCancellationRequested();
            if(observeDigest is not null)before=await observeDigest(token);
            changes=await new MafSoftwareEngineer(counted).ImplementAsync(c.Input with {
                OnOutputRejected=rejections.Add,OnAtlasInspection=_=>observations++},token);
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
        var judged=JudgeSource(c,changes);
        return new(c.Id,SourceHash(c),trial,before,after,matched,changes is not null,
            judged.Path,judged.Shape,judged.Preserved,judged.Oracle,counted.Calls,observations,
            clock.ElapsedMilliseconds,failure,changes,rejections.AsReadOnly(),counted.Transport.ToArray());
    }

    private static string SourceReply(SourceCase c,bool correct)
    {
        if(c.Input.Repair is not null)
            return JsonSerializer.Serialize(new EngineeringRepairEdits("Targeted correction to the specified function.",
                [new(c.Path,c.OldText,correct?c.NewText:c.WrongText)],["Independently verify the specified input domain."]));
        return JsonSerializer.Serialize(new EngineeringChangeSet("Implement the specified function as source text.",
            [new(c.Path,"Specified pure function",correct?c.Expected:c.Defective)],["Independently verify the specified input domain."]));
    }

    private static async Task<int> SourceSelfTestAsync()
    {
        const string model="qwen3.5:9b";
        int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new InvalidOperationException("R3 source self-test failed: "+label);
            checks++;
        }
        foreach(var operation in new[]{"generation","repair"})
        {
            var cases=SourceCases(operation,model);
            Check(cases.Length==3 && cases.Select(SourceHash).Distinct().Count()==3 &&
                cases.Select(SourceHash).SequenceEqual(SourceCases(operation,"qwen3:4b").Select(SourceHash)),
                "distinct model-independent cases");
            foreach(var c in cases)
            {
                var good=SourceReply(c,true);var wrong=SourceReply(c,false);
                var fake=new Phase5FakeMafFactory();fake.ScriptedReplies.Enqueue(good);
                var pass=await MeasureSourceAsync(c,1,fake,null,CancellationToken.None);
                Check(pass.ContractAccepted && pass.OracleCorrect && pass.ClientCalls==1 &&
                    pass.PreservesUnchangedText && fake.NoTools && fake.Purposes.Single()==MafAgentPurpose.SoftwareEngineer,
                    "production generation or exact edit: "+c.Id);
                var bad=new Phase5FakeMafFactory();bad.ScriptedReplies.Enqueue(wrong);
                var miss=await MeasureSourceAsync(c,1,bad,null,CancellationToken.None);
                Check(miss.ContractAccepted && !miss.OracleCorrect,"accepted wrong behavior: "+c.Id);
                var retry=new Phase5FakeMafFactory();retry.ScriptedReplies.Enqueue("{}");retry.ScriptedReplies.Enqueue(good);
                var recovered=await MeasureSourceAsync(c,1,retry,null,CancellationToken.None);
                Check(recovered.OracleCorrect && recovered.ClientCalls==2 && recovered.Rejections.Count==1,
                    "contract rejection and recovery: "+c.Id);
            }
            var missing=new Phase5FakeMafFactory();
            var noRun=await MeasureSourceAsync(cases[0],1,missing,
                _=>Task.FromException<string>(new StoreFailure("LOCAL_MODEL_PROVENANCE_UNAVAILABLE")),CancellationToken.None);
            Check(noRun.ClientCalls==0 && noRun.Failure=="LOCAL_MODEL_PROVENANCE_UNAVAILABLE","missing digest blocks inference");
            if(operation=="repair")
            {
                var c=cases[0];
                var changed=JsonSerializer.Serialize(new EngineeringChangeSet("Replace the unrelated source file.",
                    [new("unrelated.js","Unrelated function",c.Expected)],[]));
                var scoped=new Phase5FakeMafFactory();scoped.ScriptedReplies.Enqueue(changed);
                scoped.ScriptedReplies.Enqueue(SourceReply(c,true));
                var recovered=await MeasureSourceAsync(c,1,scoped,null,CancellationToken.None);
                Check(recovered.OracleCorrect && recovered.ClientCalls==2 &&
                    recovered.Rejections.Single().Category=="REPAIR_SCOPE","out-of-scope change rejected");
            }
        }
        Console.WriteLine($"R3_SOURCE_HARNESS_MODEL_FREE_PASS | {checks} checks");
        return 0;
    }

    private static async Task<int> RunSourceAsync(string[] args)
    {
        if(args.Length!=6 || !LocalOllamaModelCatalog.ValidLocalName(args[1]) ||
            args[2] is not ("generation" or "repair") ||
            !int.TryParse(args[3],out var repeats) || repeats is <1 or >10 ||
            !Regex.IsMatch(args[4],@"\A[0-9a-f]{40}\z"))
            throw new ArgumentException("Use source-live MODEL GENERATION_OR_REPAIR REPEATS COMMIT REPORT_PATH.");
        var model=args[1];var operation=args[2];var commit=args[4];var path=Path.GetFullPath(args[5]);
        if(File.Exists(path))throw new IOException("Report already exists.");
        var fixtures=SourceCases(operation,model);
        var results=new List<SourceTrial>();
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
                schemaVersion=1,operation=operation=="generation"?"SoftwareEngineerGeneration":"SoftwareEngineerRepair",
                suite="source-v1",role="SoftwareEngineer",model,repositoryCommit=commit,startedUtc=started,updatedUtc=DateTimeOffset.UtcNow,
                fixtures=fixtures.Select(c=>new {c.Id,sha256=SourceHash(c),c.Path,expectedSha256=Hash(c.Expected),
                    originalSha256=operation=="repair"?Hash(c.Defective):null}),
                plannedTrials=fixtures.Length*repeats,completedTrials=results.Count,observedDigests=digests,
                eventualAccepted=results.Count(x=>x.ContractAccepted),
                firstPassAccepted=results.Count(x=>x.ContractAccepted&&x.Rejections.Count==0),
                oracleCorrect=results.Count(x=>x.OracleCorrect),
                provenanceQualified=digests.Length==1?results.Count(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null):0,
                clientCalls=results.Sum(x=>x.ClientCalls),atlasObservations=results.Sum(x=>x.AtlasObservations),
                cancelled=cancel.IsCancellationRequested,
                limitations=new[]{
                    "Synthetic approved-shaped inputs; no actual store admission, writes of proposed files, compilation, source execution or receipts.",
                    "Strict lexical oracle for fixed tiny functions, not a proof of equivalence; alternative correct implementations may fail this oracle.",
                    "Repair additionally requires exact preservation of prefix/suffix outside the selected original excerpt.",
                    "Review accepted changes, summaries and verification notes manually. Existing rejection callback records category and attempt, not phase.",
                    "Client calls include possible read-only Atlas observations, not confirmed HTTP sends. Digest bracketing is not immutable inference attestation."},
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
                    var t=await MeasureSourceAsync(c,i,new LocalMafChatClientFactory(),
                        token=>catalog.ObserveExactDigestAsync(model,token),cancel.Token);
                    results.Add(t);Save();
                    Console.WriteLine($"{c.Id} trial {i}: accepted={t.ContractAccepted}; oracle={t.OracleCorrect}; preserved={t.PreservesUnchangedText}; digestMatched={t.ProvenanceMatched}; calls={t.ClientCalls}; atlas={t.AtlasObservations}; ms={t.ElapsedMs}; failure={t.Failure??"none"}");
                }
            Console.WriteLine($"R3_SOURCE_DIAGNOSTIC | {results.Count}/{fixtures.Length*repeats} trials recorded | report: {path}");
            return results.Count==fixtures.Length*repeats && !cancel.IsCancellationRequested &&
                results.Select(x=>x.DigestBefore).Distinct(StringComparer.Ordinal).Count()==1 &&
                results.All(x=>x.ProvenanceMatched&&x.OracleCorrect&&x.Failure is null)?0:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
