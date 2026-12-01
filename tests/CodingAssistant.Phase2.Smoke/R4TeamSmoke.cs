using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

internal static class R4TeamSmoke
{
    private const string Token="0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string FixtureSpecification="Create an offline browser timer. It must support start, pause and reset using mouse and keyboard. No server, network, or packages. Use plain HTML and JavaScript, a root index.html entry, and preserve exact source evidence for independent review. Functional behavior requires qualified verification.";
    // Existing full-suite upfront team scenarios, isolated from preceding
    // acceptance history. All agents here are deterministic test doubles.
    // No live Ollama, generated execution, real project DB or gate promotion.
    private sealed class SpecBoundLead : ICollaborationLead
    {
        private readonly AetCollaborationLeadFixture inner=new();
        public int Calls {get;private set;}
        public Task<CollaborationDecision> DecideAsync(CollaborationInput input,CancellationToken token)
        {
            if(input.ApprovedSpecification!=FixtureSpecification)
                throw new InvalidOperationException("Technical Lead did not receive the exact approved specification.");
            Calls++;
            return inner.DecideAsync(input,token);
        }
    }

    private sealed class RecoveryCatalog : IOllamaModelCatalog
    {
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken token)
            =>Task.FromResult<IReadOnlyList<string>>(["qwen3.5:4b","qwen2.5-coder:14b","qwen3.5:9b","qwen3.6:35b-a3b","qwen3-coder:30b"]);
    }
    private sealed class RecoveryLead : ILeadSourceReviewer
    {
        public int Calls {get;private set;}
        public Task<LeadFileAssessment> ReviewAsync(QaReviewInput input,CancellationToken token)
        {
            if(input.AgentModel!="qwen3.5:9b")throw new InvalidOperationException("Obsolete reviewer reused.");
            Calls++;
            return Task.FromResult(new LeadFileAssessment("Approved","Fixture replacement independent review of unchanged source.",[]));
        }
    }
    private sealed class RecoveryQa : IQaSourceReviewer
    {
        public int Calls {get;private set;}
        public Task<QaFileAssessment> ReviewAsync(QaReviewInput input,CancellationToken token)
        {
            if(input.AgentModel!="qwen3.6:35b-a3b")throw new InvalidOperationException("Wrong fixed QA model.");
            Calls++;
            return Task.FromResult(new QaFileAssessment("Fixture static assessment only.",[],["Independent runtime verification is still required."]));
        }
    }
    private sealed class RecoveryVerifier(bool uncertain) : IEngineeringIssueVerifier
    {
        public int Calls {get;private set;}
        public bool RejectedOrdinaryWithdrawal {get;private set;}
        public Task<IssueVerificationAssessment> VerifyAsync(IssueVerificationInput input,string model,CancellationToken token)
        {
            if(!input.PriorLeadReconsideration||input.Before.Sha256!=input.After.Sha256||model!="qwen3.5:9b"||
                input.Issue.LatestReview||input.Issue.Severity!="Major")
                throw new InvalidOperationException("Wrong historical reassessment binding.");
            Calls++;
            var withdrawn=new IssueVerificationAssessment("FindingNotSupported",
                "The fixture log marker is not a material maintainability violation of the approved requirements.",
                input.Issue.Line,input.Issue.Evidence,null);
            try
            {
                IssueVerificationStore.Parse(JsonSerializer.Serialize(withdrawn),input with {PriorLeadReconsideration=false});
            }
            catch(StoreFailure e)when(e.Code=="MODEL_OUTPUT_REJECTED"){RejectedOrdinaryWithdrawal=true;}
            return Task.FromResult(uncertain?
                new IssueVerificationAssessment("InsufficientEvidence","The historical concern cannot be independently dismissed.",null,null,null):withdrawn);
        }
    }

    internal static async Task<int> RunAsync(string[] selected)
    {
        if(selected.Length==0)selected=["continuous"];
        if(selected.Any(s=>s is not ("continuous" or "missing-path" or "out-of-scope" or "legacy-review" or "legacy-review-uncertain"))||
            selected.Distinct(StringComparer.Ordinal).Count()!=selected.Length)
            throw new ArgumentException("Select continuous, missing-path, out-of-scope, legacy-review or legacy-review-uncertain.");
        var legacy=selected.Any(s=>s.StartsWith("legacy-review",StringComparison.Ordinal));
        if(legacy&&selected.Length!=1)throw new ArgumentException("Run one legacy recovery scenario per isolated database.");
        var clock=Stopwatch.StartNew();int checks=0;
        void Check(bool condition,string label)
        {
            if(!condition)throw new InvalidOperationException("R4 focused team failed: "+label);
            checks++;
            Console.WriteLine($"R4 TEAM CHECK {checks} | {label}");
        }
        static Task<HttpResponseMessage> Post(HttpClient client,string path,object obj)=>client.PostAsJsonAsync(path,obj);
        static async Task<JsonDocument> Body(HttpResponseMessage response)=>JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root=Path.Combine(Path.GetTempPath(),"ca-r4-team-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        if(!OperatingSystem.IsWindows())File.SetUnixFileMode(root,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        WebApplication? app=null;
        try
        {
            var planner=new Phase2TechnicalLeadPlanner();
            var softwareModel=new Phase4EngineeringModel{RoutineMode=true,RoutineInitialSource=true};
            var qaModel=new Phase5QaModel{RoutineMode=true};
            var leadModel=new AetLeadReviewFixture{RoutineMode=true};
            var verifier=new AetIssueVerifierFixture{RoutineMode=true};
            var boundLead=new SpecBoundLead();
            var recoveryLead=new RecoveryLead();
            var recoveryQa=new RecoveryQa();
            var recoveryVerifier=new RecoveryVerifier(selected.Contains("legacy-review-uncertain"));
            app=ApiHost.Build([],new ApiSettings(root,Token,"http://127.0.0.1:0"),
                projectModelOverride:new Phase2DraftModel(),interviewModelOverride:new Phase2RejectUnexpectedInterview(),
                catalogOverride:legacy?new RecoveryCatalog():new Phase2Catalog(),fixtureModelAssignments:true,architectureAdvisorOverride:new Phase2Advisor(),
                implementationPlannerOverride:planner,engineeringModelOverride:softwareModel,qaReviewerOverride:legacy?recoveryQa:qaModel,
                leadReviewerOverride:legacy?recoveryLead:leadModel,issueVerifierOverride:legacy?recoveryVerifier:verifier,
                collaborationLeadOverride:boundLead,sourceSmokeOverride:new AetSmokeFixture());
            Console.WriteLine("R4 TEAM | starting disposable loopback host");
            await app.StartAsync();
            var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.Single()
                ??throw new InvalidOperationException("No fixture address.");
            Check(address.StartsWith("http://127.0.0.1:",StringComparison.Ordinal),"fixture API loopback only");
            using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false})
                {BaseAddress=new Uri(address),DefaultRequestHeaders={Authorization=new AuthenticationHeaderValue("Bearer",Token)},
                 Timeout=TimeSpan.FromSeconds(20)};
            var tasks=new TaskStore(root);var interviews=new InterviewStore(tasks);

            var fixedRoot=Path.Combine(root,"fixed-policy");
            var fixedTasks=new TaskStore(fixedRoot);
            var fixedSettings=new AgentRoleModelSettings(fixedTasks);
            fixedSettings.Initialize();
            var defaultTask=fixedTasks.CreateTask(new CreateTaskRequest("Fixed model fixture","Inspect model defaults without inference",Guid.NewGuid().ToString("N")));
            fixedSettings.Set(defaultTask.Id,"LeadSoftwareEngineer","qwen3-coder:30b","qwen3.5:4b");
            var fixedInterview=new InterviewStore(fixedTasks);
            fixedInterview.Initialize();
            var initial=fixedInterview.CommitTurn(defaultTask.Id,new InterviewTurnRequest(0,null,"qwen3.5:4b"),
                new InterviewReply("What should the application do?",false));
            fixedSettings.LockAssignments();
            var actual=fixedSettings.Read(defaultTask.Id,"qwen3.5:4b","qwen3.5:4b").ToDictionary(x=>x.Role,x=>x.Model);
            Check(actual.Count==6&&actual["ProductOwner"]=="qwen3.5:9b"&&actual["SolutionArchitect"]=="qwen3.5:9b"&&actual["TechnicalLead"]=="qwen3.5:9b"&&
                actual["SoftwareEngineer"]=="qwen2.5-coder:14b"&&actual["LeadSoftwareEngineer"]=="qwen3.5:9b"&&actual["QaEngineer"]=="qwen3.6:35b-a3b",
                "fixed roster ignores historical interview and model preferences");
            Check(fixedSettings.Resolve(defaultTask.Id,"LeadSoftwareEngineer","qwen3.5:4b")=="qwen3.5:9b",
                "existing project override cannot change fixed reviewer");
            Check(fixedSettings.Resolve(defaultTask.Id,"TechnicalLead","qwen3.5:4b")=="qwen3.5:9b",
                "older specification cannot change fixed Technical Lead");
            try
            {
                fixedSettings.Set(defaultTask.Id,"QaEngineer","qwen3.5:4b","qwen3.5:4b");
                Check(false,"fixed model mutation rejected");
            }
            catch(StoreFailure e)when(e.Code=="MODEL_ASSIGNMENTS_FIXED")
            {Check(true,"fixed model mutation rejected");}
            var continued=fixedInterview.CommitTurn(defaultTask.Id,new InterviewTurnRequest(initial.LastSequence,"Keep it offline.","qwen3.5:9b"),
                new InterviewReply("The offline requirement is clear.",true));
            Check(continued.Model=="qwen3.5:4b"&&continued.LastSequence==3,
                "older interview continues without rewriting its original model identity");
            var draft=fixedInterview.CommitSpecification(defaultTask.Id,continued.LastSequence,FixtureSpecification);
            Check(draft.Specification?.Model=="qwen3.5:9b","new specification uses fixed Product Owner");
            await using(var fixedHost=ApiHost.Build([],new ApiSettings(fixedRoot,Token,"http://127.0.0.1:0"),
                catalogOverride:new Phase2Catalog(),interviewModelOverride:new Phase2RejectUnexpectedInterview()))
            {
                await fixedHost.StartAsync();
                var fixedAddress=fixedHost.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.Single()
                    ??throw new InvalidOperationException("Missing fixed host address");
                using var fixedClient=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false})
                    {BaseAddress=new Uri(fixedAddress),DefaultRequestHeaders={Authorization=new AuthenticationHeaderValue("Bearer",Token)},Timeout=TimeSpan.FromSeconds(20)};
                using(var refusal=await Post(fixedClient,"/api/tasks/"+defaultTask.Id+"/agent-models/LeadSoftwareEngineer",new SetAgentRoleModelRequest("qwen3.5:4b")))
                using(var refusalBody=await Body(refusal))
                    Check(refusal.StatusCode==HttpStatusCode.Conflict&&refusalBody.RootElement.GetProperty("error").GetString()=="MODEL_ASSIGNMENTS_FIXED",
                        "production HTTP model mutation rejected");
                using(var unavailable=await Post(fixedClient,"/api/tasks/"+defaultTask.Id+"/interview/specification",new SpecificationRequest(continued.LastSequence)))
                using(var unavailableBody=await Body(unavailable))
                    Check(unavailable.StatusCode==HttpStatusCode.ServiceUnavailable&&unavailableBody.RootElement.GetProperty("error").GetString()=="MODEL_NOT_INSTALLED",
                        "missing fixed Product Owner fails closed despite older installed model");
                await fixedHost.StopAsync();
            }
            var decisionStore=new ArchitectureDecisionStore(tasks);
            var engineeringStore=new EngineeringRunStore(tasks,new ImplementationPlanStore(tasks,interviews));
            var aetCollabStore=new CollaborationStore(tasks);
    async Task<(string TaskId,ImplementationPlan Plan)> PrepareUpfrontProject(string title)
    {
        var fixtureTask=tasks.CreateTask(new CreateTaskRequest(title,
            "Create an offline static web timer with mouse and keyboard controls",Guid.NewGuid().ToString("N")));
        // Fresh projects do not inherit the role selections of taskBound.
        // Exercise the real owner selection API using only catalogued fixture
        // models; keep the production missing-model admission gate intact.
        foreach(var (role,model) in new[]{
            ("SoftwareEngineer",AgentRoleModelSettings.PreferredCoder),
            ("LeadSoftwareEngineer","qwen3.5:4b"),
            ("QaEngineer","qwen3.5:4b")})
        {
            using var selection=await Post(client,"/api/tasks/"+fixtureTask.Id+"/agent-models/"+role,
                new SetAgentRoleModelRequest(model));
            Check(selection.StatusCode==HttpStatusCode.OK,
                "upfront fixture owner selects an installed model: "+role);
        }
        var fixtureFirst=interviews.CommitTurn(fixtureTask.Id,new InterviewTurnRequest(0,null,"qwen3.5:4b"),
            new InterviewReply("What are the timer controls?",false));
        var fixtureAnswer=interviews.CommitTurn(fixtureTask.Id,new InterviewTurnRequest(fixtureFirst.LastSequence,
            "Start, stop and reset. No server or packages.","qwen3.5:4b"),
            new InterviewReply("Should the timer work offline?",true));
        var fixtureDraft=interviews.CommitSpecification(fixtureTask.Id,fixtureAnswer.LastSequence,FixtureSpecification);
        var fixtureSpec=interviews.Approve(fixtureTask.Id,new ApproveSpecificationRequest(
            fixtureDraft.Specification!.Version,fixtureDraft.Specification.Sha256)).Specification!;
        var newStack=decisionStore.Propose(fixtureTask.Id,new ProposeArchitectureDecisionRequest(
            1,fixtureSpec.Version,fixtureSpec.Sha256,"technology-stack","static","Choose offline files with no package manager.",[
                new("static","Static HTML and JavaScript","Offline, no installation","Manual DOM interaction","static-web"),
                new("react","React and TypeScript","Reusable UI","Requires a build system",null)],0));
        decisionStore.Review(fixtureTask.Id,"technology-stack",new ReviewArchitectureDecisionRequest(
            1,1,newStack.ProposalSha256,"Approve","static","APPROVE "+newStack.ProposalSha256));
        var newStyle=decisionStore.Propose(fixtureTask.Id,new ProposeArchitectureDecisionRequest(
            1,fixtureSpec.Version,fixtureSpec.Sha256,"architecture-style","modular","Simple component boundaries for a small timer.",[
                new("modular","Small event modules","Low complexity","Manual module boundaries",null),
                new("layers","Full layered architecture","Explicit dependencies","Extra boilerplate",null)],0));
        decisionStore.Review(fixtureTask.Id,"architecture-style",new ReviewArchitectureDecisionRequest(
            1,1,newStyle.ProposalSha256,"Approve","modular","APPROVE "+newStyle.ProposalSha256));
        using var fixtureReadiness=await client.GetAsync("/api/tasks/"+fixtureTask.Id+"/draft-build/architecture");
        using var fixtureReadinessBody=await Body(fixtureReadiness);
        var fixtureArchitecture=fixtureReadinessBody.RootElement.GetProperty("architectureSha256").GetString()!;
        var readiness=DraftArchitecturePolicy.Readiness(tasks,interviews,fixtureTask.Id);
        var outline=await planner.PlanAsync(fixtureTask.Objective,fixtureSpec.Content,readiness,
            "qwen3.5:4b",CancellationToken.None);
        var fixtureProposed=new ImplementationPlanStore(tasks,interviews).Propose(fixtureTask.Id,
            new GenerateImplementationPlanRequest(1,fixtureSpec.Version,fixtureSpec.Sha256,fixtureArchitecture,0),
            "qwen3.5:4b",outline);
        return (fixtureTask.Id,fixtureProposed);
    }

    var upfrontStore=new UpfrontTeamAuthorizationStore(tasks);
    foreach(var scenario in selected)
    {
        Console.WriteLine("R4 TEAM SCENARIO START | "+scenario);
        var scenarioClock=Stopwatch.StartNew();
        var (upfrontTask,upfrontPlan)=await PrepareUpfrontProject("Upfront fixture "+scenario);
        var upfrontPath="/api/tasks/"+upfrontTask;
        var upfrontRequest=new ApproveImplementationPlanRequest(1,upfrontPlan.Revision,upfrontPlan.PlanSha256,
            "APPROVE "+upfrontPlan.PlanSha256,new UpfrontRepairAuthorization(
                scenario=="continuous"?["app.js"]:scenario=="out-of-scope"?["index.html"]:["missing.js"],4));
        using(var accepted=await Post(client,upfrontPath+"/implementation-plan/approve",upfrontRequest))
            Check(accepted.StatusCode==HttpStatusCode.OK,"one explicit plan and future repair approval: "+scenario);
        using(var replay=await Post(client,upfrontPath+"/implementation-plan/approve",upfrontRequest))
            Check(replay.StatusCode==HttpStatusCode.Conflict,"combined owner approval cannot be replayed: "+scenario);
        Console.WriteLine("R4 TEAM | exact plan/repair authorization admitted; awaiting source-only collaboration");
        UpfrontTeamAuthorization? intent=null;
        CollaborationSnapshot? team=null;
        for(var poll=0;poll<800;poll++)
        {
            intent=upfrontStore.Read(upfrontTask);
            team=aetCollabStore.Latest(upfrontTask);
            if(intent?.State=="Stopped"||team?.Job.State is "AwaitingVerification" or "Escalated" or "Failed")break;
            await Task.Delay(25);
        }
        Console.WriteLine($"R4 TEAM | intent={intent?.State}:{intent?.Reason}; team={team?.Job.State}:{team?.Job.Reason}; elapsed={scenarioClock.Elapsed.TotalSeconds:F2}s");
        var current=engineeringStore.Latest(upfrontTask)??throw new InvalidOperationException("No admitted source run.");
        if(scenario=="continuous")
        {
            var policy=new EngineeringDelegationStore(tasks).Read(upfrontTask);
            var progress=new RepairProgressStore(tasks).Read(upfrontTask,current.Job.Id);
            Check(intent is {State:"Bound"}&&team?.Job.State=="AwaitingVerification"&&
                policy?.RoutineRepair is { } routineRepair &&
                routineRepair.BaselineRunId==intent.RunId &&
                routineRepair.Paths.SequenceEqual(new[]{"app.js"}) &&
                routineRepair.MaximumRepairs==4 &&
                progress.Attempts.Count==2&&progress.Attempts.All(a=>a.IndependentStaticResolution),
                "single approval completes generation plus two independently reassessed delegated repairs: "+team?.Job.Reason);
            var delivery=new DeliveryEvidenceStore(tasks).Read(upfrontTask);
            // AET-8.4: the seven verification states must stay distinct and must
            // not collapse. Completed source generation and independent static
            // review never advance build success, test execution, test pass,
            // functional verification or delivery readiness without independent
            // qualified runtime evidence, which no supported profile supplies.
            Check(!delivery.DeliveryAllowed && !delivery.EngineeringComplete && !delivery.ProductAccepted &&
                delivery.Verification.BuildStatus=="NOT_VERIFIED" &&
                delivery.Verification.FunctionalStatus=="NOT_VERIFIED" &&
                (delivery.Verification.Stage is "SOURCE_GENERATED" or "STATIC_INSPECTION_COMPLETE") &&
                delivery.Blockers.Contains("QUALIFIED_VERIFICATION_REQUIRED") &&
                delivery.Blockers.Contains("PRODUCT_ACCEPTANCE_REQUIRED"),
                "continuous source-only team cannot collapse static review into build, functional verification or delivery");
        }
        else if(scenario=="out-of-scope")
            Check(intent is {State:"Bound"} && team?.Job.State=="Escalated" &&
                team.Job.Reason=="REPAIR_SCOPE_VIOLATION" && current.Job.Id==intent.RunId &&
                current.Job.State=="Generated" && new RepairProgressStore(tasks).Read(upfrontTask,current.Job.Id).Attempts.Count==0,
                "out-of-scope routine repair escalates once without exposing manual repair approval or writing candidate source");
        else
            Check(intent is {State:"Stopped",Reason:"REPAIR_SCOPE_VIOLATION"} &&
                current.Job.State=="Generated"&&team is null&&new EngineeringDelegationStore(tasks).Read(upfrontTask) is null,
                "missing future path stops handoff without granting broader authority or discarding generated source");
        if(legacy)
        {
            // Reproduce the user's saved source + obsolete completed review +
            // stopped session. The first generated source remains unchanged.
            var approvedPlan=new ImplementationPlanStore(tasks,interviews).Read(upfrontTask).Plan!;
            var reviews=new LeadReviewStore(tasks);
            var oldReview=reviews.Start(upfrontTask,current,approvedPlan,"qwen3-coder:30b");
            foreach(var file in current.Files)
            {
                var assessment=file.Path=="app.js"?
                    new LeadFileAssessment("ChangesRequested","Historical fixture finding to be independently reconsidered.",
                        [new LeadFinding("Major","Maintainability",file.Path,1,"console.log('routine-one')",
                            "The historical reviewer alleges a blocking logging style concern.",
                            "Replace the logging style.","Inspect the exact saved source independently.")]):
                    new LeadFileAssessment("Approved","No concern on this fixture file.",[]);
                reviews.Save(upfrontTask,oldReview.Id,file,assessment);
            }
            reviews.Finish(upfrontTask,oldReview.Id,"Reviewed");
            var originalSha=QaReviewStore.Fingerprint(current.Files);
            var delegation=new EngineeringDelegationStore(tasks);
            var proposed=delegation.Propose(upfrontTask,new ProposeDelegationRequest(0,approvedPlan.PlanSha256,
                ["ScheduleWork","ReviewCode","ReviewAcceptance","RequestRepair","SendMessage","WriteSource"],
                new RoutineRepairScope(current.Job.Id,originalSha,["app.js"],4)));
            var approvedPolicy=delegation.Approve(upfrontTask,new ApproveDelegationRequest(proposed.Revision,proposed.PolicySha256,"APPROVE "+proposed.PolicySha256));
            var request=new StartCollaborationRequest(current.Job.Id,originalSha,approvedPlan.PlanSha256,approvedPolicy.Revision,approvedPolicy.PolicySha256);
            var oldJob=aetCollabStore.Start(upfrontTask,request,"qwen3.5:4b");
            var oldIssue=new EngineeringIssueStore(tasks).Read(upfrontTask,current.Job.Id).Issues.Single();
            aetCollabStore.Record(upfrontTask,oldJob.Id,new CollaborationDecision("ClassifyIssue","The old model incorrectly treats logging as unspecified requirements.",oldIssue.Id,"SpecificationAmbiguity"));
            aetCollabStore.Record(upfrontTask,oldJob.Id,new CollaborationDecision("Escalate","The historical model stopped on an alleged requirement ambiguity."));
            new AgentRoleModelSettings(tasks).LockAssignments();
            using(var retry=await Post(client,upfrontPath+"/collaboration",request))
                Check(retry.StatusCode==HttpStatusCode.Accepted,"retry admits the same saved source and delegation");
            CollaborationSnapshot? recovered=null;
            for(var poll=0;poll<800;poll++)
            {
                recovered=aetCollabStore.Latest(upfrontTask);
                if(recovered?.Job.Id!=oldJob.Id&&recovered?.Job.State is ("AwaitingVerification" or "Escalated" or "Failed"))break;
                await Task.Delay(25);
            }
            var latestReview=reviews.Latest(upfrontTask);
            var historical=new EngineeringIssueStore(tasks).Read(upfrontTask,current.Job.Id).Issues.Single(i=>i.Id==oldIssue.Id);
            Check(latestReview?.Job.Model=="qwen3.5:9b"&&latestReview.Job.Id!=oldReview.Id&&
                latestReview.Job.State=="Reviewed"&&recoveryLead.Calls==current.Files.Count&&
                reviews.Get(upfrontTask,oldReview.Id).Job.Model=="qwen3-coder:30b",
                "obsolete review replaced by actual fixed-role review; old receipt preserved");
            Check(recovered?.Steps.First().Action=="ReviewCode"&&recoveryVerifier.Calls==1&&
                historical.Verifications.Count==1&&historical.Verifications[0].Current&&
                historical.Verifications[0].CandidateSourceSha256==originalSha&&recoveryVerifier.RejectedOrdinaryWithdrawal,
                "explicit exact historical reassessment recorded; ordinary withdrawal rejected");
            var uncertain=selected.Contains("legacy-review-uncertain");
            Check(uncertain?
                recovered?.Job.State=="Escalated"&&recoveryQa.Calls==0&&historical.State!="WithdrawnByReviewer":
                recovered?.Job.State=="AwaitingVerification"&&recovered.Job.Reason=="QUALIFIED_VERIFICATION_REQUIRED"&&
                    recoveryQa.Calls==current.Files.Count&&historical.State=="WithdrawnByReviewer",
                uncertain?"uncertain historical claim blocks QA":"unsupported historical claim independently withdrawn; QA runs and verification gate reached");
            var after=engineeringStore.Latest(upfrontTask)!;
            Check(after.Job.Id==current.Job.Id&&QaReviewStore.Fingerprint(after.Files)==originalSha&&
                delegation.Read(upfrontTask)?.PolicySha256==approvedPolicy.PolicySha256&&
                new RepairProgressStore(tasks).Read(upfrontTask,current.Job.Id).Attempts.Count==0&&
                !new DeliveryEvidenceStore(tasks).Read(upfrontTask).DeliveryAllowed,
                "same source, same delegation, no repair, no delivery authority");
        }
        var reread=new UpfrontTeamAuthorizationStore(new TaskStore(root)).Read(upfrontTask);
        Check(reread?.State==intent?.State&&reread?.RunId==intent?.RunId,
            "upfront authority is durable across store reconstruction: "+scenario);
        Console.WriteLine($"R4 TEAM SCENARIO PASS | {scenario} | {scenarioClock.Elapsed.TotalSeconds:F2}s");
    }


            if(selected.Contains("continuous"))Check(boundLead.Calls>0,"coordination invoked Technical Lead with exact approved specification");
            Console.WriteLine($"R4 TEAM FOCUSED PASS | {checks} checks | {clock.Elapsed.TotalSeconds:F2}s | scripted source-only; no live models or generated execution");
            return 0;
        }
        finally
        {
            if(app is not null){await app.StopAsync();await app.DisposeAsync();}
            try{Directory.Delete(root,true);}catch(IOException){Console.WriteLine("R4 TEAM | temporary database cleanup deferred by file lock");}
        }
    }
}
