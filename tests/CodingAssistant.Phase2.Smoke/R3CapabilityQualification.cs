using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Api;

internal static partial class R3RecheckQualification
{
    // Deliberately separate capability probe. No production format override,
    // agent assignment, application admission, tool access or generated execution.
    private sealed record CapabilityCase(string Id,string Instruction,JsonElement Schema,
        string Expected, int NumPredict);
    private sealed record CapabilityTrial(string FixtureId,string FixtureSha256,string Format,int TrialNumber,
        string? DigestBefore,string? DigestAfter,bool ProvenanceMatched,int HttpSendAttempts,
        int? HttpStatus,bool? SchemaConforming,bool? ExpectedAnswer,string? DoneReason,
        long? PromptTokens,long? CompletionTokens,long? LoadDurationNs,long? TotalDurationNs,
        long ElapsedMs,string? Failure);
    private static readonly JsonSerializerOptions CapabilityWire=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    private static CapabilityCase[] CapabilityCases(string suite="capability-v1")
    {
        var interview=JsonSerializer.SerializeToElement(LocalInterviewModel.InterviewOutputSchema);
        if(suite=="nullable-v1")
        {
            // Representative recheck response schema. Nullable fields remain
            // unions; outcome-dependent evidence rules are checked separately.
            var recheck=JsonSerializer.SerializeToElement(new{
                type="object",properties=new{
                    outcome=new{type="string",@enum=new[]{"StillPresent","InsufficientEvidence","ResolvedByStaticEvidence","ChallengeSupported"}},
                    rationale=new{type="string",minLength=12,maxLength=1500},
                    line=new{type=new[]{"integer","null"}},
                    evidence=new{type=new[]{"string","null"}},
                    architectureChoiceSha256=new{type=new[]{"string","null"}}
                },required=new[]{"outcome","rationale","line","evidence","architectureChoiceSha256"},additionalProperties=false
            });
            return [
                new("interview-ready-v1",
                    "All owner decisions are settled: a personal offline checklist saves items locally. Return JSON with a brief readiness summary mentioning checklist, readyForSpecification true, and OMIT the choice property entirely. Do not ask a question or propose source generation.",
                    interview,"ready",750),
                new("recheck-resolved-v1",
                    "The integer eligibility requirement is age at least 18. The candidate line 2 is return age >= 18; and replaces the old threshold 16. Return JSON outcome ResolvedByStaticEvidence, line 2, evidence exactly return age >= 18;, architectureChoiceSha256 JSON null, and a concise rationale. No tests ran.",
                    recheck,"resolved",1800),
                new("recheck-insufficient-v1",
                    "No candidate source was supplied. Return JSON outcome InsufficientEvidence, line null, evidence null, architectureChoiceSha256 null, and a concise rationale explaining missing evidence. No tests ran.",
                    recheck,"recheck-insufficient",1800)
            ];
        }
        if(suite!="capability-v1")throw new ArgumentException("Unknown capability suite.");
        // Exact fixed reply shape for a read-only diagnostic; representative
        // conditional nullable fields, not a claim of a full production schema.
        var cause=JsonSerializer.SerializeToElement(new {
            type="object",properties=new {
                findings=new {type="array",minItems=1,maxItems=1,items=new {
                    type="object",properties=new {
                        issueId=new {type="string",@enum=new[]{"fixture-issue"}},
                        outcome=new {type="string",@enum=new[]{"InsufficientEvidence"}},
                        causePath=new {type="null"},line=new {type="null"},evidence=new {type="null"},
                        rationale=new {type="string",minLength=12,maxLength=600},
                        alternativeStrategy=new {type="null"}
                    },required=new[]{"issueId","outcome","causePath","line","evidence","rationale","alternativeStrategy"},
                    additionalProperties=false
                }}
            },required=new[]{"findings"},additionalProperties=false
        });
        return [
            new("interview-choice-v1",
                "Return only a JSON object with message asking whether a checklist should persist after reload, readyForSpecification false, and choice with kind single and exactly two options: Persist and Reset. Do not ask another question.",
                interview,"choice",750),
            new("root-cause-null-v1",
                "Return only JSON with findings array of exactly one object. The issueId is fixture-issue, outcome InsufficientEvidence, causePath, line, evidence, and alternativeStrategy are JSON null, and rationale is a sentence explaining that no source is available. No other fields. Do not invent source.",
                cause,"insufficient",1800)
        ];
    }
    private static string CapabilityHash(CapabilityCase c)=>Hash(JsonSerializer.Serialize(c));

    // Narrow independent validator for only the schema keywords used in the
    // frozen probe fixtures. Unknown keywords fail rather than silently pass.
    private static bool MatchesCapabilitySchema(JsonElement value,JsonElement schema)
    {
        if(schema.ValueKind!=JsonValueKind.Object)return false;
        foreach(var p in schema.EnumerateObject())
            if(p.Name is not ("type" or "properties" or "required" or "additionalProperties" or
                "items" or "minItems" or "maxItems" or "enum" or "minLength" or "maxLength"))return false;
        if(!schema.TryGetProperty("type",out var type))return false;
        bool Kind(string? name)=>name switch {
            "object"=>value.ValueKind==JsonValueKind.Object,
            "array"=>value.ValueKind==JsonValueKind.Array,
            "string"=>value.ValueKind==JsonValueKind.String,
            "boolean"=>value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "integer"=>value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out _),
            "null"=>value.ValueKind==JsonValueKind.Null,
            _=>false
        };
        bool kind=type.ValueKind==JsonValueKind.String?Kind(type.GetString()):
            type.ValueKind==JsonValueKind.Array&&type.EnumerateArray().Any(t=>t.ValueKind==JsonValueKind.String&&Kind(t.GetString()));
        if(!kind)return false;
        if(schema.TryGetProperty("enum",out var allowed)&&
            !allowed.EnumerateArray().Any(x=>x.GetRawText()==value.GetRawText()))return false;
        if(value.ValueKind==JsonValueKind.String)
        {
            var length=value.GetString()!.Length;
            if(schema.TryGetProperty("minLength",out var min)&&length<min.GetInt32())return false;
            if(schema.TryGetProperty("maxLength",out var max)&&length>max.GetInt32())return false;
        }
        if(value.ValueKind==JsonValueKind.Array)
        {
            if(schema.TryGetProperty("minItems",out var min)&&value.GetArrayLength()<min.GetInt32())return false;
            if(schema.TryGetProperty("maxItems",out var max)&&value.GetArrayLength()>max.GetInt32())return false;
            if(schema.TryGetProperty("items",out var items)&&value.EnumerateArray().Any(x=>!MatchesCapabilitySchema(x,items)))return false;
        }
        if(value.ValueKind==JsonValueKind.Object)
        {
            if(schema.TryGetProperty("required",out var required)&&
                required.EnumerateArray().Any(x=>!value.TryGetProperty(x.GetString()!,out _)))return false;
            if(value.EnumerateObject().Select(p=>p.Name).Distinct(StringComparer.Ordinal).Count()!=value.EnumerateObject().Count())return false;
            foreach(var property in value.EnumerateObject())
            {
                if(schema.TryGetProperty("properties",out var properties)&&properties.TryGetProperty(property.Name,out var child))
                {
                    if(!MatchesCapabilitySchema(property.Value,child))return false;
                }
                else if(schema.TryGetProperty("additionalProperties",out var extra)&&extra.ValueKind==JsonValueKind.False)return false;
            }
        }
        return true;
    }
    private static (bool Schema,bool Answer) JudgeCapability(CapabilityCase c,string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return(false,false);
        try
        {
            using var json=JsonDocument.Parse(raw);
            var x=json.RootElement;
            if(!MatchesCapabilitySchema(x,c.Schema))return(false,false);
            if(c.Expected=="choice")
            {
                if(x.GetProperty("readyForSpecification").GetBoolean()||!x.TryGetProperty("choice",out var choice))
                    return(true,false);
                var options=choice.GetProperty("options").EnumerateArray().Select(o=>o.GetString()).ToArray();
                var message=x.GetProperty("message").GetString()!;
                return(true,choice.GetProperty("kind").GetString()=="single"&&options.SequenceEqual(new[]{"Persist","Reset"})&&
                    message.Contains("reload",StringComparison.OrdinalIgnoreCase)&&message.Count(ch=>ch=='?')==1);
            }
            if(c.Expected=="ready")
                return(true,x.GetProperty("readyForSpecification").GetBoolean()&&
                    !x.TryGetProperty("choice",out _)&&x.GetProperty("message").GetString()!.Contains("checklist",StringComparison.OrdinalIgnoreCase)&&
                    !x.GetProperty("message").GetString()!.Contains('?'));
            if(c.Expected is "resolved" or "recheck-insufficient")
            {
                var outcome=x.GetProperty("outcome").GetString();
                var line=x.GetProperty("line");var evidence=x.GetProperty("evidence");
                if(x.GetProperty("architectureChoiceSha256").ValueKind!=JsonValueKind.Null)return(true,false);
                return(true,c.Expected=="resolved"?
                    outcome=="ResolvedByStaticEvidence"&&line.ValueKind==JsonValueKind.Number&&line.GetInt64()==2&&
                    evidence.ValueKind==JsonValueKind.String&&evidence.GetString()=="return age >= 18;":
                    outcome=="InsufficientEvidence"&&line.ValueKind==JsonValueKind.Null&&evidence.ValueKind==JsonValueKind.Null);
            }
            return(true,true); // baseline fixed shape pins every non-prose field
        }
        catch(JsonException){return(false,false);}
    }
    private static int CapabilitySelfTest()
    {
        var cases=CapabilityCases();int checks=0;
        void Check(bool condition,string label)
        {if(!condition)throw new InvalidOperationException("R3 capability self-test: "+label);checks++;}
        Check(cases.Length==2&&cases.Select(CapabilityHash).Distinct().Count()==2&&
            cases.Select(CapabilityHash).SequenceEqual(CapabilityCases().Select(CapabilityHash)),"stable fixture hashes");
        const string goodChoice="""{"message":"Should items persist after reload?","readyForSpecification":false,"choice":{"kind":"single","options":["Persist","Reset"]}}""";
        const string goodCause="""{"findings":[{"issueId":"fixture-issue","outcome":"InsufficientEvidence","causePath":null,"line":null,"evidence":null,"rationale":"No source is supplied for assessment.","alternativeStrategy":null}]}""";
        Check(JudgeCapability(cases[0],goodChoice)==(true,true),"exact interview schema");
        Check(JudgeCapability(cases[0],goodChoice.Replace("\"single\"","\"multiple\""))==(true,false),"schema alone is not correct choice");
        Check(JudgeCapability(cases[0],goodChoice.Replace("\"single\"","\"invalid\""))==(false,false),"invalid enum");
        Check(JudgeCapability(cases[0],"""{"message":"Ready?","readyForSpecification":false}""")== (true,false),"optional choice absent");
        Check(JudgeCapability(cases[0],goodChoice.Replace("\"Persist\",\"Reset\"","\"Persist\""))==(false,false),"array length");
        Check(JudgeCapability(cases[0],goodChoice.Replace("\"message\":","\"extra\":true,\"message\":"))==(false,false),"additional properties");
        Check(JudgeCapability(cases[1],goodCause)==(true,true),"required nulls");
        Check(JudgeCapability(cases[1],goodCause.Replace("\"line\":null,",""))==(false,false),"missing required null");
        Check(JudgeCapability(cases[1],goodCause.Replace("\"line\":null","\"line\":1"))==(false,false),"wrong null type");
        Check(JudgeCapability(cases[1],goodCause.Replace("fixture-issue","invented"))==(false,false),"wrong issue identity");
        Check(JudgeCapability(cases[1],"{}")==(false,false),"wrong structure");
        Check(JudgeCapability(cases[1],"{")==(false,false),"invalid JSON");
        var expanded=CapabilityCases("nullable-v1");
        Check(expanded.Length==3&&expanded.Select(CapabilityHash).Distinct().Count()==3&&
            expanded.Select(CapabilityHash).SequenceEqual(CapabilityCases("nullable-v1").Select(CapabilityHash)),"expanded fixture identity");
        const string ready="""{"message":"Checklist requirements complete.","readyForSpecification":true}""";
        const string resolved="""{"outcome":"ResolvedByStaticEvidence","rationale":"The threshold matches the requirement.","line":2,"evidence":"return age >= 18;","architectureChoiceSha256":null}""";
        const string insufficient="""{"outcome":"InsufficientEvidence","rationale":"Candidate source is missing.","line":null,"evidence":null,"architectureChoiceSha256":null}""";
        Check(JudgeCapability(expanded[0],ready)==(true,true),"optional choice omitted");
        Check(JudgeCapability(expanded[0],goodChoice.Replace("false","true"))==(true,false),"schema accepts inappropriate choice");
        Check(JudgeCapability(expanded[1],resolved)==(true,true),"union concrete evidence");
        Check(JudgeCapability(expanded[1],resolved.Replace("\"line\":2","\"line\":null"))==(true,false),"schema permits semantic evidence omission");
        Check(JudgeCapability(expanded[1],resolved.Replace("\"line\":2","\"line\":2.5"))==(false,false),"noninteger rejected");
        Check(JudgeCapability(expanded[2],insufficient)==(true,true),"union nullable evidence");
        Check(JudgeCapability(expanded[2],insufficient.Replace("\"architectureChoiceSha256\":null","\"architectureChoiceSha256\":\"invented\""))==(true,false),"schema cannot establish challenge authority");
        Console.WriteLine($"R3_CAPABILITY_HARNESS_MODEL_FREE_PASS | {checks} checks");return 0;
    }
    private static async Task<CapabilityTrial> MeasureCapabilityAsync(CapabilityCase c,string model,string format,int trial,
        LocalOllamaModelCatalog catalog,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromMinutes(9));
        var token=timeout.Token;var clock=Stopwatch.StartNew();
        string? before=null,after=null,failure=null,done=null;int sends=0;int? status=null;
        bool? schema=null,answer=null;long? prompt=null,completion=null,load=null,total=null;
        try
        {
            before=await catalog.ObserveExactDigestAsync(model,token);
            using var handler=new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false};
            using var client=new HttpClient(handler){
                BaseAddress=new Uri("http://127.0.0.1:11434/"),Timeout=TimeSpan.FromMinutes(8),
                MaxResponseContentBufferSize=130000};
            object wireFormat=format=="schema"?(object)c.Schema:"json";
            // Identical synthetic instruction in both arms. No tools field,
            // external URLs, streaming, model pull or fallback.
            var body=new {model,stream=false,think=false,format=wireFormat,
                messages=new[]{new{role="system",content="Return only the requested JSON response. Do not execute anything."},
                    new{role="user",content=c.Instruction}},
                options=new{temperature=0.2,num_predict=c.NumPredict,num_ctx=8192}};
            using var request=new HttpRequestMessage(HttpMethod.Post,"api/chat"){
                Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json")};
            token.ThrowIfCancellationRequested();
            sends++;
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseContentRead,token);
            status=(int)response.StatusCode;
            if(!response.IsSuccessStatusCode)
                failure=response.StatusCode==HttpStatusCode.NotFound?"MODEL_NOT_INSTALLED":"HTTP_"+status;
            else
            {
                var payload=await response.Content.ReadAsStringAsync(token);
                using var parsed=JsonDocument.Parse(payload);
                var root=parsed.RootElement;
                if(root.ValueKind!=JsonValueKind.Object)throw new JsonException();
                long? Number(string key)=>root.TryGetProperty(key,out var n)&&n.ValueKind==JsonValueKind.Number&&n.TryGetInt64(out var i)?i:null;
                prompt=Number("prompt_eval_count");completion=Number("eval_count");
                load=Number("load_duration");total=Number("total_duration");
                if(root.TryGetProperty("done_reason",out var reason)&&reason.ValueKind==JsonValueKind.String)
                    done=reason.GetString() switch {"stop"=>"stop","length"=>"length",_=>"other"};
                if(done=="length")failure="MODEL_OUTPUT_TRUNCATED";
                else if(!root.TryGetProperty("message",out var message)||message.ValueKind!=JsonValueKind.Object||
                    !message.TryGetProperty("content",out var content)||content.ValueKind!=JsonValueKind.String)
                    failure="MODEL_OUTPUT_REJECTED";
                else if(string.IsNullOrWhiteSpace(content.GetString()))
                    failure=message.TryGetProperty("thinking",out var thinking)&&thinking.ValueKind==JsonValueKind.String&&
                        !string.IsNullOrWhiteSpace(thinking.GetString())?"MODEL_THINKING_ONLY":"MODEL_OUTPUT_REJECTED";
                else (schema,answer)=JudgeCapability(c,content.GetString());
            }
        }
        catch(StoreFailure e){failure=e.Code;}
        catch(OperationCanceledException){failure=owner.IsCancellationRequested?"CANCELLED":"PROBE_TIMEOUT";}
        catch(HttpRequestException){failure="LOCAL_MODEL_UNAVAILABLE";}
        catch(JsonException){failure="MODEL_OUTPUT_REJECTED";}
        catch(Exception e){failure="UNEXPECTED_"+e.GetType().Name;}
        if(before is not null&&!token.IsCancellationRequested)
        {
            try{after=await catalog.ObserveExactDigestAsync(model,token);}
            catch(StoreFailure e){failure??=e.Code;}
            catch(OperationCanceledException){failure??=owner.IsCancellationRequested?"CANCELLED":"PROBE_TIMEOUT";}
            catch(Exception e){failure??="UNEXPECTED_"+e.GetType().Name;}
        }
        var matched=before is not null&&before==after;
        if(!matched)failure??="MODEL_DIGEST_UNCONFIRMED_OR_CHANGED";
        return new(c.Id,CapabilityHash(c),format,trial,before,after,matched,sends,status,schema,answer,
            done,prompt,completion,load,total,clock.ElapsedMilliseconds,failure);
    }
    private static async Task<int> RunCapabilityAsync(string[] args)
    {
        if(args.Length!=6||!LocalOllamaModelCatalog.ValidLocalName(args[1])||
            !int.TryParse(args[2],out var repeats)||repeats is <1 or >10||
            !Regex.IsMatch(args[3],@"\A[0-9a-f]{40}\z"))
            throw new ArgumentException("Use capability-live MODEL REPEATS COMMIT REPORT_PATH SUITE.");
        var model=args[1];var commit=args[3];var path=Path.GetFullPath(args[4]);
        if(File.Exists(path))throw new IOException("Report already exists.");
        var suite=args[5];var cases=CapabilityCases(suite);var results=new List<CapabilityTrial>();var catalog=new LocalOllamaModelCatalog();
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=handler;var started=DateTimeOffset.UtcNow;
        void Save()
        {
            var digests=results.SelectMany(t=>new[]{t.DigestBefore,t.DigestAfter}).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var report=new{schemaVersion=1,operation="OllamaNativeSchemaCapability",suite,
                model,repositoryCommit=commit,startedUtc=started,updatedUtc=DateTimeOffset.UtcNow,
                settings=new{temperature=0.2,num_ctx=8192,stream=false,think=false,timeoutSeconds=480},
                fixtures=cases.Select(c=>new{c.Id,sha256=CapabilityHash(c),schema=c.Schema,num_predict=c.NumPredict}),
                plannedTrials=cases.Length*2*repeats,completedTrials=results.Count,observedDigests=digests,
                httpSendAttempts=results.Sum(t=>t.HttpSendAttempts),httpResponses=results.Count(t=>t.HttpStatus is not null),
                schemaConforming=results.Count(t=>t.SchemaConforming==true),expectedAnswer=results.Count(t=>t.ExpectedAnswer==true),
                cancelled=cancel.IsCancellationRequested,
                limitations=new[]{"Direct fixed loopback capability probe, not a production agent invocation or schema promotion.",
                    "Exact existing interview schema and representative root-cause or recheck shapes, depending on suite. Other contracts and schema branches remain unmeasured.",
                    "HTTP SendAsync attempts are counted at the call boundary; response status confirms a response, not server execution count. Catalog requests excluded.",
                    "No raw responses, prompts or hidden reasoning retained; prose rationale correctness not scored.",
                    "Digest bracketing is not immutable inference attestation. No generated source or execution."},trials=results};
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
                    foreach(var format in i%2==1?new[]{"json","schema"}:new[]{"schema","json"})
                    {
                        if(cancel.IsCancellationRequested)break;
                        var t=await MeasureCapabilityAsync(c,model,format,i,catalog,cancel.Token);
                        results.Add(t);Save();
                        Console.WriteLine($"{c.Id} {format} trial {i}: status={t.HttpStatus}; schema={t.SchemaConforming}; expected={t.ExpectedAnswer}; sends={t.HttpSendAttempts}; ms={t.ElapsedMs}; failure={t.Failure??"none"}");
                    }
            Console.WriteLine($"R3_CAPABILITY_DIAGNOSTIC | {results.Count}/{cases.Length*2*repeats} trials recorded | report: {path}");
            return results.Count==cases.Length*2*repeats&&!cancel.IsCancellationRequested&&
                results.Select(t=>t.DigestBefore).Distinct(StringComparer.Ordinal).Count()==1&&
                results.All(t=>t.ProvenanceMatched&&t.Failure is null&&t.ExpectedAnswer==true)?0:2;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
