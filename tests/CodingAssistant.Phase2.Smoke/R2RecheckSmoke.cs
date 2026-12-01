using System.Diagnostics;
using CodingAssistant.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Data.Sqlite;

internal static class R2RecheckSmoke
{
    private static readonly string[] Scenarios=new string[]{"manual","auto-success","auto-exhausted","auto-terminal",
            "startup-success","startup-cancelled","startup-exhausted","startup-stale","startup-revoked","startup-limit","startup-committed","startup-committed-stale","startup-committed-missing","classification-atomic","proposal-atomic","terminal-escalate","terminal-verification","legacy-classification","legacy-proposal","legacy-terminal",
            "routine-startup","routine-revoked","routine-stale","routine-cancelled","routine-limit","routine-legacy","routine-admitted","routine-out-of-scope"};

    internal static async Task<int> RunAsync(IReadOnlyList<string>? selected=null)
    {
        var scenarios=selected is {Count:>0}?selected:Scenarios;
        if(scenarios.Any(s=>!Scenarios.Contains(s,StringComparer.Ordinal)) ||
            scenarios.Distinct(StringComparer.Ordinal).Count()!=scenarios.Count)
            throw new ArgumentException("Unknown or duplicate R2 scenario. Available: "+string.Join(", ",Scenarios));
        var elapsed=Stopwatch.StartNew();
        var checks=0;
        foreach(var scenario in scenarios)
            checks+=await RunScenarioAsync(scenario);
        var marker=scenarios.Count==Scenarios.Length?"R2 RECHECK FOCUSED PASS":"R2 RECHECK SCENARIO PASS";
        Console.WriteLine($"{marker} | {checks} checks | {elapsed.Elapsed.TotalSeconds:F2}s");
        return checks;
    }

    private sealed class RoutineDispatchFixture : IEngineeringTaskModel
    {
        public int Calls {get;private set;}
        public Task<EngineeringChangeSet> ImplementAsync(EngineeringTaskInput input,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Calls++;
            // Test durable dispatch, not model quality or recursive repair.
            throw new StoreFailure("MODEL_OUTPUT_REJECTED");
        }
    }

    private static async Task<int> RunScenarioAsync(string scenario)
    {
        var checks=0;
        void Check(bool condition,string label)
        {
            if(!condition)throw new Exception("R2 focused acceptance failed: "+label);
            checks++;
        }
        void Reject(Action action,string expected)
        {
            try{action();throw new Exception("Expected rejection: "+expected);}
            catch(StoreFailure error){Check(error.Code==expected,"expected "+expected+"; actual "+error.Code);}
        }
        var root=Path.Combine(Path.GetTempPath(),"ca-r2-focused-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        if(!OperatingSystem.IsWindows())File.SetUnixFileMode(root,
            UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        WebApplication? app=null;
        try
        {
            // Boot the production schema and injected deterministic services.
            // No model server, browser, generated code execution or prior full
            // suite history is needed for this independent scenario.
            var verifier=new AetIssueVerifierFixture();
            var lead=new AetCollaborationLeadFixture();
            var routineScenario=scenario.StartsWith("routine-",StringComparison.Ordinal);
            var routineEngineer=new RoutineDispatchFixture();
            WebApplication BuildFixtureHost()=>ApiHost.Build([],new ApiSettings(root,
                "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","http://127.0.0.1:0"),
                projectModelOverride:new Phase2DraftModel(),
                interviewModelOverride:new Phase2RejectUnexpectedInterview(),
                catalogOverride:new Phase2Catalog(),fixtureModelAssignments:true,
                architectureAdvisorOverride:new Phase2Advisor(),
                implementationPlannerOverride:new Phase2TechnicalLeadPlanner(),
                engineeringModelOverride:routineScenario?routineEngineer:new Phase4EngineeringModel(),
                qaReviewerOverride:new Phase5QaModel(),
                leadReviewerOverride:new AetLeadReviewFixture(),
                issueVerifierOverride:verifier,collaborationLeadOverride:lead,sourceSmokeOverride:new AetSmokeFixture());
            app=BuildFixtureHost();
            await app.StartAsync();
            var tasks=new TaskStore(root);
            var interviews=new InterviewStore(tasks);
            var task=tasks.CreateTask(new CreateTaskRequest("Focused recovery fixture",
                "Create an offline static web timer with mouse and keyboard controls",Guid.NewGuid().ToString("N")));
            var taskId=task.Id;
            var models=new AgentRoleModelSettings(tasks);
            foreach(var role in new[]{"TechnicalLead","LeadSoftwareEngineer","QaEngineer","SoftwareEngineer"})
                models.Set(taskId,role,"qwen3.5:4b","qwen3.5:4b");
            var first=interviews.CommitTurn(taskId,new InterviewTurnRequest(0,null,"qwen3.5:4b"),
                new InterviewReply("What are the timer controls?",false));
            var second=interviews.CommitTurn(taskId,new InterviewTurnRequest(first.LastSequence,
                "Start, stop and reset. No server or packages.","qwen3.5:4b"),
                new InterviewReply("Should the timer work without internet?",true));
            var draft=interviews.CommitSpecification(taskId,second.LastSequence,
                ("Create an offline browser timer. It must support a start button, "+
                "pause and reset using mouse and keyboard; no server or packages. "+
                "Use approved technical choices and save files as an untested draft. ").PadRight(210,'z'));
            var spec=interviews.Approve(taskId,new ApproveSpecificationRequest(
                draft.Specification!.Version,draft.Specification.Sha256)).Specification!;
            var architecture=new ArchitectureDecisionStore(tasks);
            var stack=architecture.Propose(taskId,new ProposeArchitectureDecisionRequest(
                1,spec.Version,spec.Sha256,"technology-stack","static","Choose offline files with no package manager.",[
                    new("static","Static HTML and JavaScript","Offline, no installation","Manual DOM interaction","static-web"),
                    new("react","React and TypeScript","Reusable UI","Requires a build system",null)],0));
            architecture.Review(taskId,"technology-stack",new ReviewArchitectureDecisionRequest(
                1,1,stack.ProposalSha256,"Approve","static","APPROVE "+stack.ProposalSha256));
            var style=architecture.Propose(taskId,new ProposeArchitectureDecisionRequest(
                1,spec.Version,spec.Sha256,"architecture-style","modular","Simple component boundaries for a small timer.",[
                    new("modular","Small event modules","Low complexity","Manual module boundaries",null),
                    new("layers","Full layered architecture","Explicit dependencies","Extra boilerplate",null)],0));
            architecture.Review(taskId,"architecture-style",new ReviewArchitectureDecisionRequest(
                1,1,style.ProposalSha256,"Approve","modular","APPROVE "+style.ProposalSha256));
            var readiness=DraftArchitecturePolicy.Readiness(tasks,interviews,taskId);
            Check(readiness.ReadyForSourceGeneration,"approved architecture");
            var outline=await new Phase2TechnicalLeadPlanner().PlanAsync(task.Objective,spec.Content,
                readiness,"qwen3.5:4b",CancellationToken.None);
            var plans=new ImplementationPlanStore(tasks,interviews);
            var proposed=plans.Propose(taskId,new GenerateImplementationPlanRequest(
                1,spec.Version,spec.Sha256,readiness.ArchitectureSha256!,0),"qwen3.5:4b",outline);
            var plan=plans.Approve(taskId,new ApproveImplementationPlanRequest(
                1,proposed.Revision,proposed.PlanSha256,"APPROVE "+proposed.PlanSha256));
            var engineering=new EngineeringRunStore(tasks,plans);
            var qa=new QaReviewStore(tasks,plans);
            var proposals=new RepairProposalStore(tasks);
            var cycles=new RepairCycleStore(tasks,engineering,qa,proposals);
            var collaboration=new CollaborationStore(tasks);
            var reviews=new LeadReviewStore(tasks);
            var verification=new IssueVerificationStore(tasks);

            var original=engineering.Start(taskId,plan,"qwen3.5:4b");
            engineering.StartTask(taskId,original.Id,"timer-interface");
            engineering.CompleteTask(taskId,original.Id,"timer-interface",new EngineeringChangeSet(
                "Saved the offline browser entry.",[new EngineeringFileChange("index.html","Browser entry point",
                    "<!doctype html><html><body><button id='start'>Start</button><script src='app.js'></script></body></html>")],
                ["Independently verify browser interaction."]));
            engineering.StartTask(taskId,original.Id,"timer-state");
            engineering.CompleteTask(taskId,original.Id,"timer-state",new EngineeringChangeSet(
                "Saved the original timer behavior.",[new EngineeringFileChange("app.js","Timer behavior",
                    "document.getElementById('start').addEventListener('click', () => { console.log('start'); });")],
                ["Independently verify timer behavior."]));
            engineering.Finish(taskId,original.Id,true,null);
            var baseSource=engineering.Get(taskId,original.Id);
            var baseHash=QaReviewStore.Fingerprint(baseSource.Files);
            var delegation=new EngineeringDelegationStore(tasks);
            var policy=delegation.Propose(taskId,new ProposeDelegationRequest(
                0,plan.PlanSha256,routineScenario?
                    ["ScheduleWork","ReviewCode","ReviewAcceptance","RequestRepair","SendMessage","WriteSource"]:
                    ["ScheduleWork","ReviewCode","ReviewAcceptance","RequestRepair","SendMessage"],
                routineScenario?new RoutineRepairScope(original.Id,baseHash,
                    scenario=="routine-out-of-scope"?["index.html"]:["app.js"],1):null));
            policy=delegation.Approve(taskId,new ApproveDelegationRequest(
                policy.Revision,policy.PolicySha256,"APPROVE "+policy.PolicySha256));
            StartCollaborationRequest Request(string runId,string sourceHash)
                =>new(runId,sourceHash,plan.PlanSha256,policy.Revision,policy.PolicySha256);
            if(scenario=="routine-out-of-scope")
            {
                // Exercise the actual coordinator, not a direct store-only
                // simulation: review app.js with only index.html delegated.
                var coordinated=await app.Services.GetRequiredService<CollaborationCoordinator>()
                    .StartAsync(taskId,Request(original.Id,baseHash),CancellationToken.None);
                var scopeStopped=collaboration.Get(taskId,coordinated.Id);
                var stopWait=Stopwatch.StartNew();
                while(scopeStopped.Job.State=="Running" && stopWait.Elapsed<TimeSpan.FromSeconds(15))
                {
                    await Task.Delay(50);
                    scopeStopped=collaboration.Get(taskId,coordinated.Id);
                }
                var scopeDiagnostic=$"state={scopeStopped.Job.State}; reason={scopeStopped.Job.Reason}; "+
                    $"steps={string.Join(",",scopeStopped.Steps.Select(x=>x.Action))}";
                Check(scopeStopped.Job.State=="Escalated" && scopeStopped.Job.Reason=="REPAIR_SCOPE_VIOLATION",
                    "out-of-scope delegated repair escalates instead of failing or asking for manual approval | "+scopeDiagnostic);
                var scopeStoppedProposal=proposals.Latest(taskId);
                Check(scopeStoppedProposal is not null &&
                    scopeStopped.Steps.Select(x=>x.Action).SequenceEqual(["ReviewCode","ClassifyIssue","RequestOwnerRepair"]) &&
                    scopeStopped.Steps.Last().ReferenceId==scopeStoppedProposal.Id && lead.Calls==2,
                    "exact review, classification and proposal retained without rediscovery");
                Check(cycles.Latest(taskId) is null && routineEngineer.Calls==0 &&
                    engineering.Latest(taskId)!.Job.Id==original.Id &&
                    QaReviewStore.Fingerprint(engineering.Get(taskId,original.Id).Files)==baseHash,
                    "no candidate, source invocation or source mutation outside approved scope");
                using(var db=tasks.Open())
                {
                    Check(TaskStore.Scalar(db,null,"SELECT 1 FROM engineering_routine_dispatch_intents WHERE parent_id=@id",
                        ("@id",coordinated.Id)) is null &&
                        TaskStore.Scalar(db,null,"SELECT 1 FROM engineering_routine_repair_admissions WHERE task_id=@task",
                        ("@task",taskId)) is null,"no dispatch intent or delegated budget consumption");
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_activity
                        WHERE task_id=@task AND kind='CollaborationStopped' AND reference_id=@id
                        """,("@task",taskId),("@id",coordinated.Id))=="1","one durable terminal checkpoint");
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT 1 FROM engineering_agent_communications
                        WHERE task_id=@task AND kind='RepairRequested'
                        """,("@task",taskId)) is null,"no out-of-scope engineer repair notification");
                }
                collaboration.Recover();
                Check(collaboration.Get(taskId,coordinated.Id).Job.State=="Escalated" &&
                    collaboration.ReadStartupRoutineDispatches().Items.Count==0 &&
                    !collaboration.Preview(taskId).CanResume,"restart cannot dispatch the rejected finding");
                Reject(()=>collaboration.Resume(taskId,coordinated.Id,Request(original.Id,baseHash)),"RESUME_NOT_AVAILABLE");
                Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
                return checks;
            }
            var parent=collaboration.Start(taskId,Request(original.Id,baseHash),"qwen3.5:4b");

            // Complete the actual review and issue decision using production
            // stores. Direct invocation exposes original admission stack
            // traces instead of hiding them behind a stopped job summary.
            void CompleteReview(CollaborationRun job,EngineeringRunSnapshot snapshot)
            {
                var reviewStep=collaboration.RecordMandatoryReview(taskId,job.Id,
                    CollaborationStore.MandatoryReview(collaboration.Prepare(taskId,job.Id))!);
                var review=reviews.Start(taskId,snapshot,plan,"qwen3.5:4b",new(job.Id,reviewStep.Sequence));
                foreach(var file in snapshot.Files)
                {
                    var report=file.Path=="app.js" && scenario!="terminal-verification"
                        ?new LeadFileAssessment("ChangesRequested","Independent fixture finding.",
                            [new LeadFinding("Major","Correctness","app.js",1,"console.log",
                                "The timer requires independent behavior verification.",
                                "Inspect and correct the timer implementation.","Verify the timer independently.")])
                        :new LeadFileAssessment("Approved","No static concern in this fixture file.",[]);
                    reviews.Save(taskId,review.Id,file,report);
                }
                reviews.Finish(taskId,review.Id,"Reviewed");
            }
            CompleteReview(parent,baseSource);
            if(scenario.StartsWith("terminal-",StringComparison.Ordinal))
            {
                var awaiting=scenario=="terminal-verification";
                if(awaiting)
                {
                    var qaStep=collaboration.RecordMandatoryReview(taskId,parent.Id,
                        CollaborationStore.MandatoryReview(collaboration.Prepare(taskId,parent.Id))!);
                    var qaRun=qa.Start(taskId,baseSource,plan,"qwen3.5:4b",new(parent.Id,qaStep.Sequence));
                    foreach(var file in baseSource.Files)
                        qa.SaveFileReport(taskId,qaRun.Id,file,new QaFileAssessment(
                            "Independent static inspection found no blocking issue in this file.",[],
                            ["Run separately authorized runtime acceptance checks."]));
                    qa.Finish(taskId,qaRun.Id,true,null);
                }
                var terminalObserved=collaboration.Prepare(taskId,parent.Id);
                var terminalAction=awaiting?"AwaitQualifiedVerification":"Escalate";
                var terminalDecision=new CollaborationDecision(terminalAction,awaiting?
                    "Independent runtime evidence remains required.":"Escalate the unresolved source concern for the owner.");
                Check(terminalObserved.AllowedActions.Contains(terminalAction),"terminal action admitted by current host evidence");
                using(var db=tasks.Open())
                    TaskStore.Execute(db,null,"""
                        CREATE TRIGGER fixture_terminal_checkpoint_failure
                        BEFORE UPDATE OF state ON engineering_collaborations
                        WHEN NEW.state IN ('Escalated','AwaitingVerification')
                        BEGIN SELECT RAISE(ABORT,'fixture terminal checkpoint failure'); END
                        """);
                try
                {
                    collaboration.RecordObservedDecision(taskId,parent.Id,terminalDecision,terminalObserved);
                    throw new Exception("Expected injected terminal checkpoint failure");
                }
                catch(SqliteException error){Check(error.SqliteErrorCode==19,"injected terminal checkpoint failure");}
                var terminalRollback=collaboration.Get(taskId,parent.Id);
                Check(terminalRollback.Job.State=="Running" &&
                    terminalRollback.Steps.SequenceEqual(terminalObserved.Steps),
                    "terminal failure rolls back decision and link");
                using(var db=tasks.Open())
                {
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_activity
                        WHERE task_id=@task AND kind='CollaborationStopped' AND reference_id=@id
                        """,("@task",taskId),("@id",parent.Id))=="0","terminal failure leaves no false stop receipt");
                    TaskStore.Execute(db,null,"DROP TRIGGER fixture_terminal_checkpoint_failure");
                }
                var terminalStep=collaboration.RecordObservedDecision(taskId,parent.Id,terminalDecision,terminalObserved);
                var terminalState=awaiting?"AwaitingVerification":"Escalated";
                var terminalReason=awaiting?"QUALIFIED_VERIFICATION_REQUIRED":"LEAD_ESCALATION";
                var terminalSaved=collaboration.Get(taskId,parent.Id);
                Check(terminalSaved.Job.State==terminalState && terminalSaved.Job.Reason==terminalReason &&
                    terminalStep.ReferenceId==parent.Id && terminalSaved.Steps.Last()==terminalStep,
                    "terminal decision and actual checkpoint commit atomically");
                collaboration.Recover();
                collaboration.Recover();
                var terminalRecovered=collaboration.Get(taskId,parent.Id);
                Check(terminalRecovered.Job.State==terminalState && terminalRecovered.Job.Reason==terminalReason &&
                    terminalRecovered.Steps.SequenceEqual(terminalSaved.Steps) &&
                    !collaboration.Preview(taskId).CanResume && collaboration.ReadStartupRechecks().Items.Count==0,
                    "startup cannot replay completed terminal decision");
                Reject(()=>collaboration.Resume(taskId,parent.Id,Request(original.Id,baseHash)),"RESUME_NOT_AVAILABLE");
                Reject(()=>collaboration.RecordObservedDecision(taskId,parent.Id,terminalDecision,terminalObserved),"INVALID_STATE");
                Check(proposals.Latest(taskId) is null && cycles.Latest(taskId) is null &&
                    engineering.Latest(taskId)!.Job.Id==original.Id,
                    "terminal checkpoint does not grant repair or source authority");
                Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
                return checks;
            }
            var issue=new EngineeringIssueStore(tasks).Read(taskId,original.Id).Issues.Single();
            var classification=new CollaborationDecision(
                "ClassifyIssue","The actual source concern needs a scoped correction.",issue.Id,"ImplementationDefect");
            var observed=collaboration.Prepare(taskId,parent.Id);
            if(scenario.StartsWith("legacy-",StringComparison.Ordinal))
            {
                // Reproduce pre-atomic-release database shape, not a new
                // admission path. A recorded old intent is not a receipt.
                var legacyAction=scenario=="legacy-classification"?"ClassifyIssue":
                    scenario=="legacy-proposal"?"RequestOwnerRepair":"Escalate";
                using(var db=tasks.Open())
                    TaskStore.Execute(db,null,"""
                        INSERT INTO engineering_collaboration_steps(collaboration_id,sequence,action,issue_id,rationale,created_utc)
                        VALUES(@id,2,@action,@issue,'Legacy fixture incomplete decision.',@utc)
                        """,("@id",parent.Id),("@action",legacyAction),("@issue",issue.Id),
                        ("@utc",DateTimeOffset.UtcNow.ToString("O")));
                collaboration.Recover();
                var legacyPreview=collaboration.Preview(taskId);
                Check(!legacyPreview.CanStart && !legacyPreview.CanResume &&
                    legacyPreview.Reason=="LEGACY_ACTION_AMBIGUOUS","legacy unresolved action fails closed");
                Reject(()=>collaboration.Resume(taskId,parent.Id,Request(original.Id,baseHash)),"LEGACY_ACTION_AMBIGUOUS");
                Reject(()=>collaboration.Start(taskId,Request(original.Id,baseHash),"qwen3.5:4b"),"LEGACY_ACTION_AMBIGUOUS");
                var legacySnapshot=collaboration.Get(taskId,parent.Id);
                Check(legacySnapshot.Steps.Last().Action==legacyAction &&
                    legacySnapshot.Steps.Last().ReferenceId is null &&
                    collaboration.ReadStartupRechecks().Items.Count==0 &&
                    proposals.Latest(taskId) is null && cycles.Latest(taskId) is null,
                    "legacy history preserved with no fabricated effect or authority");
                Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
                return checks;
            }
            if(scenario=="classification-atomic")
            {
                // Fail after the actual classification row is inserted but
                // before its collaboration receipt link can commit.
                using(var db=tasks.Open())
                    TaskStore.Execute(db,null,"""
                        CREATE TRIGGER fixture_classification_link_failure
                        BEFORE UPDATE OF reference_id ON engineering_collaboration_steps
                        WHEN NEW.action='ClassifyIssue'
                        BEGIN SELECT RAISE(ABORT,'fixture classification link failure'); END
                        """);
                try
                {
                    collaboration.RecordObservedDecision(taskId,parent.Id,classification,observed);
                    throw new Exception("Expected injected classification persistence failure");
                }
                catch(SqliteException error){Check(error.SqliteErrorCode==19,"injected receipt-link constraint failure");}
                using(var db=tasks.Open())
                {
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_issue_decisions WHERE task_id=@task
                        """,("@task",taskId))=="0","failed atomic commit leaves no classified effect");
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_collaboration_steps
                        WHERE collaboration_id=@id AND action='ClassifyIssue'
                        """,("@id",parent.Id))=="0","failed atomic commit leaves no orphan step");
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_activity WHERE task_id=@task
                        AND kind='IssueDecisionRecorded'
                        """,("@task",taskId))=="0","failed atomic commit leaves no false activity receipt");
                    TaskStore.Execute(db,null,"DROP TRIGGER fixture_classification_link_failure");
                }
                var exact=collaboration.RecordObservedDecision(taskId,parent.Id,classification,observed);
                var classified=new EngineeringIssueStore(tasks).Read(taskId,original.Id).Issues.Single();
                Check(classified.Decisions.Count==1 && classified.State=="ConfirmedDefect" &&
                    exact.ReferenceId==classified.Id+":"+classified.Decisions.Single().Revision,
                    "classification effect and exact receipt committed together");
                collaboration.Recover();
                collaboration.Resume(taskId,parent.Id,Request(original.Id,baseHash));
                var recovered=collaboration.Prepare(taskId,parent.Id);
                Check(recovered.Steps.Count(x=>x.Action=="ClassifyIssue")==1 &&
                    recovered.Steps.Single(x=>x.Action=="ClassifyIssue").ReferenceId==exact.ReferenceId &&
                    !recovered.AllowedActions.Contains("ClassifyIssue") &&
                    recovered.AllowedActions.Contains("RequestOwnerRepair"),"restart preserves classification and advances to repair decision");
                Reject(()=>collaboration.RecordObservedDecision(taskId,parent.Id,classification,observed),"MODEL_OUTPUT_REJECTED");
                Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
                return checks;
            }
            _=collaboration.RecordObservedDecision(taskId,parent.Id,classification,observed);
            var repairDecision=new CollaborationDecision(
                "RequestOwnerRepair","Request exact scoped repair for the confirmed finding.",issue.Id);
            var repairObserved=collaboration.Prepare(taskId,parent.Id);
            if(scenario=="proposal-atomic")
            {
                using(var db=tasks.Open())
                    TaskStore.Execute(db,null,"""
                        CREATE TRIGGER fixture_proposal_checkpoint_failure
                        BEFORE UPDATE OF state ON engineering_collaborations
                        WHEN NEW.state='AwaitingOwner'
                        BEGIN SELECT RAISE(ABORT,'fixture proposal checkpoint failure'); END
                        """);
                try
                {
                    collaboration.RecordObservedDecision(taskId,parent.Id,repairDecision,repairObserved);
                    throw new Exception("Expected injected proposal checkpoint failure");
                }
                catch(SqliteException error){Check(error.SqliteErrorCode==19,"injected final checkpoint failure");}
                Check(proposals.Latest(taskId) is null && cycles.Latest(taskId) is null,
                    "failed checkpoint commits no proposal or repair authority");
                var rollback=collaboration.Get(taskId,parent.Id);
                Check(rollback.Job.State=="Running" && rollback.Steps.All(x=>x.Action!="RequestOwnerRepair"),
                    "failed checkpoint leaves no orphan step");
                using(var db=tasks.Open())
                {
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_agent_communications
                        WHERE task_id=@task AND kind='RepairRequested'
                        """,("@task",taskId))=="0","failed checkpoint rolls back team message");
                    TaskStore.Execute(db,null,"DROP TRIGGER fixture_proposal_checkpoint_failure");
                }
                var exact=collaboration.RecordObservedDecision(taskId,parent.Id,repairDecision,repairObserved);
                var saved=proposals.Latest(taskId)!;
                var waiting=collaboration.Get(taskId,parent.Id);
                Check(saved.Id==exact.ReferenceId && waiting.Job.State=="AwaitingOwner" &&
                    waiting.Job.Reason=="EXACT_REPAIR_APPROVAL_REQUIRED" &&
                    waiting.Steps.Last().ReferenceId==saved.Id,"proposal and owner gate commit atomically");
                Check(cycles.Latest(taskId) is null && engineering.Latest(taskId)!.Job.Id==original.Id,
                    "proposal does not authorize a new source run");
                Check(new AgentCommunicationStore(tasks).List(taskId,role:"SoftwareEngineer",direction:"inbox")
                    .Count(message=>message.RunId==original.Id && message.Kind=="RepairRequested")==1,
                    "actual assignment-bound repair message commits exactly once");
                collaboration.Recover();
                var restart=collaboration.Get(taskId,parent.Id);
                Check(restart.Job.State=="AwaitingOwner" && restart.Steps.Last().ReferenceId==saved.Id &&
                    proposals.Latest(taskId)!.Id==saved.Id && collaboration.ReadStartupRechecks().Items.Count==0,
                    "restart preserves owner approval boundary and exact proposal");
                Reject(()=>collaboration.RecordObservedDecision(taskId,parent.Id,repairDecision,repairObserved),"INVALID_STATE");
                Check(proposals.Propose(taskId,new(null,issue.References.Last().ReviewId)).Id==saved.Id,
                    "direct proposal reuse returns same immutable receipt");
                Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
                return checks;
            }
            var repairStep=collaboration.RecordObservedDecision(taskId,parent.Id,repairDecision,repairObserved);
            var proposal=proposals.Latest(taskId)!;
            if(proposal.Id!=repairStep.ReferenceId)throw new Exception("Missing atomic repair proposal receipt");
            if(routineScenario)
            {
                var intent=collaboration.PrepareRoutineDispatch(taskId,parent.Id,false);
                Check(intent.ProposalId==proposal.Id && intent.Path=="app.js" && intent.FindingIndex==0 &&
                    intent.EngineerModel=="qwen3.5:4b" && intent.QaModel=="qwen3.5:4b" &&
                    cycles.Latest(taskId) is null,"exact journaled intent is not itself repair admission");
                string? admittedId=null;
                if(scenario=="routine-revoked")
                    delegation.Revoke(taskId,new ApproveDelegationRequest(policy.Revision,policy.PolicySha256,
                        "REVOKE "+policy.PolicySha256));
                else if(scenario=="routine-stale")
                    models.Set(taskId,"SoftwareEngineer","qwen2.5-coder:14b","qwen3.5:4b");
                else if(scenario=="routine-cancelled")
                    collaboration.EscalateRoutineCheckpoint(taskId,parent.Id,"OWNER_CANCELLED");
                else if(scenario=="routine-limit")
                    collaboration.PrepareRoutineDispatch(taskId,parent.Id,true);
                else if(scenario=="routine-legacy")
                {
                    using var legacyDb=tasks.Open();
                    TaskStore.Execute(legacyDb,null,"DELETE FROM engineering_routine_dispatch_intents WHERE parent_id=@id",
                        ("@id",parent.Id));
                }
                else if(scenario=="routine-admitted")
                    admittedId=cycles.StartRoutine(taskId,new StartRepairCycleRequest(proposal.Id,null,
                        [new RepairSelection(intent.Path,intent.FindingIndex)],parent.Id),plan,
                        intent.EngineerModel,intent.RecoveryTarget,intent.QaModel).Id;
                await app.StopAsync();
                await app.DisposeAsync();
                app=null;
                app=BuildFixtureHost();
                var routineEligible=scenario is "routine-startup" or "routine-revoked" or "routine-stale";
                Check(app.Services.GetRequiredService<StartupRoutineCandidates>().Items.Count==(routineEligible?1:0),
                    "routine startup selection excludes cancelled, legacy, exhausted and admitted actions | "+scenario);
                await app.StartAsync();
                var routineRecovery=app.Services.GetServices<IHostedService>().OfType<CollaborationRestartRecovery>().Single();
                await routineRecovery.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(15));
                var success=scenario=="routine-startup";
                var hasAdmission=success||admittedId is not null;
                var recoveredCycle=cycles.Latest(taskId)?.Cycle;
                var routineWait=Stopwatch.StartNew();
                while(success && recoveredCycle?.State=="Running" && routineWait.Elapsed<TimeSpan.FromSeconds(15))
                {
                    await Task.Delay(50);
                    recoveredCycle=cycles.Latest(taskId)?.Cycle;
                }
                var recoveredParent=collaboration.Get(taskId,parent.Id);
                var routineDiagnostic=$"{scenario}: state={recoveredParent.Job.State}; reason={recoveredParent.Job.Reason}; cycle={recoveredCycle?.State}";
                Check((recoveredCycle is not null)==hasAdmission &&
                    (admittedId is null || recoveredCycle?.Id==admittedId) &&
                    (!hasAdmission || recoveredCycle?.ProposalId==proposal.Id),
                    "only exact eligible dispatch creates one cycle | "+routineDiagnostic);
                Check(recoveredParent.Job.State==(hasAdmission?"AwaitingOwner":"Escalated") &&
                    recoveredParent.Job.Reason==(hasAdmission?"ROUTINE_REPAIR_DISPATCH_PENDING":
                        scenario=="routine-revoked"?"DELEGATION_NOT_AUTHORIZED":
                        scenario=="routine-stale"?"ROUTINE_DISPATCH_BINDING_CHANGED":
                        scenario=="routine-cancelled"?"OWNER_CANCELLED":"PROCESS_INTERRUPTED"),
                    "checkpoint recovery preserves or stops existing parent | "+routineDiagnostic);
                using(var db=tasks.Open())
                {
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_routine_repair_admissions WHERE task_id=@task
                        """,("@task",taskId))==(hasAdmission?"1":"0"),
                        "exact delegated budget consumed only by real admission");
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_collaboration_repairs WHERE parent_id=@id
                        """,("@id",parent.Id))==(hasAdmission?"1":"0"),
                        "parent linked at most once");
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_activity WHERE task_id=@task
                        AND kind='RoutineRepairStartupResumed' AND reference_id=@id
                        """,("@task",taskId),("@id",parent.Id))==
                            (success||scenario=="routine-limit"?"1":"0"),
                        "startup attempt is persisted and host-owned");
                }
                Check(routineEngineer.Calls==(success?1:0) &&
                    QaReviewStore.Fingerprint(engineering.Get(taskId,original.Id).Files)==baseHash,
                    "no duplicate source invocation or original-source mutation");
                collaboration.Recover();
                Check(collaboration.ReadStartupRoutineDispatches().Items.Count==0,
                    "second restart cannot dispatch the same checkpoint again");
                Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
                return checks;
            }
            new RepairTriageStore(tasks).Classify(taskId,proposal.Id,new ClassifyRepairFindingRequest(
                "app.js",0,"ImplementationDefect","Owner confirms the exact fixture source defect."));
            var cycle=cycles.Start(taskId,new StartRepairCycleRequest(proposal.Id,"REPAIR "+proposal.SourceSha256,
                [new RepairSelection("app.js",0)],parent.Id),plan,"qwen3.5:4b");
            var work=cycles.WorkItemId(taskId,cycle.Id);
            engineering.StartTask(taskId,cycle.EngineeringRunId,work);
            engineering.CompleteTask(taskId,cycle.EngineeringRunId,work,new EngineeringChangeSet(
                "Repaired the exact timer source.",[new EngineeringFileChange("app.js","Timer behavior",
                    "document.getElementById('start').addEventListener('click', () => { console.log('repaired start'); });")],
                ["Independently verify timer behavior."]));
            engineering.Finish(taskId,cycle.EngineeringRunId,true,null);
            cycles.SetState(taskId,cycle.Id,"Generated");
            var candidate=engineering.Get(taskId,cycle.EngineeringRunId);
            var request=Request(candidate.Job.Id,QaReviewStore.Fingerprint(candidate.Files));
            if(scenario.StartsWith("auto-",StringComparison.Ordinal))
            {
                verifier.RemainingRecheckFailures=scenario=="auto-exhausted"?2:1;
                verifier.RecheckFailureCode=scenario=="auto-terminal"?"MODEL_OUTPUT_REJECTED":"LOCAL_MODEL_UNAVAILABLE";
                var coordinator=app.Services.GetRequiredService<CollaborationCoordinator>();
                var automatic=await coordinator.StartAsync(taskId,request,CancellationToken.None,cycle.Id);
                var wait=Stopwatch.StartNew();
                var snapshot=collaboration.Get(taskId,automatic.Id);
                while(snapshot.Job.State=="Running" && wait.Elapsed<TimeSpan.FromSeconds(15))
                {
                    await Task.Delay(50);
                    snapshot=collaboration.Get(taskId,automatic.Id);
                }
                var diagnostic=$"{scenario}: state={snapshot.Job.State}; reason={snapshot.Job.Reason}; "+
                    $"steps={string.Join(",",snapshot.Steps.Select(x=>x.Action))}";
                var success=scenario=="auto-success";
                Check(snapshot.Job.State==(success?"AwaitingOwner":"Failed") &&
                    snapshot.Job.Reason==(success?"EXACT_REPAIR_APPROVAL_REQUIRED":verifier.RecheckFailureCode),
                    "automatic coordinator outcome | "+diagnostic);
                Check(snapshot.Steps.Select(x=>x.Action).SequenceEqual(success?
                    ["ReviewCode","RecheckIssue","ClassifyIssue","RequestOwnerRepair"]:new[]{"ReviewCode","RecheckIssue"}) &&
                    snapshot.Steps[0].ReferenceId is not null &&
                    (snapshot.Steps[1].ReferenceId is not null)==success &&
                    lead.Calls==(success?2:0),
                    "same action and no repeated review or TL rediscovery | "+diagnostic);
                using(var db=tasks.Open())
                {
                    var journal=TaskStore.Scalar(db,null,"""
                        SELECT state||':'||CAST(attempts AS TEXT)||':'||COALESCE(receipt_id,'none')
                        FROM engineering_recheck_actions WHERE collaboration_id=@id AND sequence=2 AND claim_id IS NULL
                        """,("@id",automatic.Id));
                    var expected=success?"Succeeded:2:"+snapshot.Steps[1].ReferenceId:
                        scenario=="auto-exhausted"?"Failed:2:none":"Failed:1:none";
                    Check(journal==expected,"durable bounded automatic attempts | "+diagnostic+"; journal="+journal);
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_activity WHERE task_id=@task
                        AND kind='IssueStaticRecheckRetryScheduled' AND reference_id=@id AND reference_sequence=2
                        """,("@task",taskId),("@id",automatic.Id))==(scenario=="auto-terminal"?"0":"1"),
                        "host retry event matches the allowlist | "+diagnostic);
                }
                if(!success)Check(!collaboration.Preview(taskId).CanResume && !collaboration.Preview(taskId).CanStart,
                    "terminal or exhausted action cannot be replayed | "+diagnostic);
                Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
                return checks;
            }
            var child=collaboration.Start(taskId,request,"qwen3.5:4b",cycle.Id);
            CompleteReview(child,candidate);
            var input=collaboration.Prepare(taskId,child.Id);
            var mandatory=CollaborationStore.MandatoryReview(input);
            Check(mandatory?.Action=="RecheckIssue","mandatory original finding recheck");
            var step=collaboration.RecordMandatoryReview(taskId,child.Id,mandatory!);
            var admission=new CollaborationAdmission(child.Id,step.Sequence);
            var verifyRequest=new VerifyEngineeringIssueRequest(original.Id,issue.Id,candidate.Job.Id,request.SourceSha256);
            Check(step.ReferenceId is null && step.IssueId==issue.Id,"exact unlinked action admitted");
            var claim=verification.ClaimAction(taskId,admission,verifyRequest);
            Check(claim.RemainingAttempts==2,"two original response attempts");
            Reject(()=>verification.ClaimAction(taskId,admission,verifyRequest),"RECHECK_ATTEMPTS_UNAVAILABLE");
            if(scenario.StartsWith("startup-",StringComparison.Ordinal))
            {
                var reviewReference=collaboration.Get(taskId,child.Id).Steps[0].ReferenceId;
                verification.BeginAttempt(taskId,claim);
                IssueVerification? committed=null;
                if(scenario=="startup-cancelled")
                    collaboration.CancelPendingRecheck(taskId,child.Id);
                else if(scenario=="startup-exhausted")
                    verification.BeginAttempt(taskId,claim);
                else if(scenario=="startup-stale")
                    models.Set(taskId,"LeadSoftwareEngineer","qwen2.5-coder:14b","qwen3.5:4b");
                else if(scenario=="startup-revoked")
                    delegation.Revoke(taskId,new ApproveDelegationRequest(policy.Revision,policy.PolicySha256,
                        "REVOKE "+policy.PolicySha256));
                else if(scenario=="startup-limit")
                {
                    // The first restart admitted the action but the host was
                    // lost again before another response could be reserved.
                    collaboration.Recover();
                    var firstStartup=collaboration.ReadStartupRechecks().Items.Single();
                    collaboration.ResumeStartupRecheck(firstStartup);
                }
                else if(scenario.StartsWith("startup-committed",StringComparison.Ordinal))
                {
                    var preRestartAssessment=await verifier.VerifyAsync(claim.Input,claim.Model,CancellationToken.None);
                    committed=verification.RecordClaim(taskId,claim,preRestartAssessment);
                    if(scenario=="startup-committed-stale")
                        models.Set(taskId,"LeadSoftwareEngineer","qwen2.5-coder:14b","qwen3.5:4b");
                    else if(scenario=="startup-committed-missing")
                    {
                        using var missingDb=tasks.Open();
                        TaskStore.Execute(missingDb,null,"DELETE FROM engineering_issue_verifications WHERE id=@id",
                            ("@id",committed.Id));
                    }
                }
                var callsBeforeRestart=verifier.RecheckCalls;
                // Dispose and rebuild the actual API host over the same
                // private database. The startup service must select and
                // dispatch the action, without invoking a resume endpoint.
                await app.StopAsync();
                await app.DisposeAsync();
                app=null;
                app=BuildFixtureHost();
                var startupCandidates=app.Services.GetRequiredService<StartupRecheckCandidates>().Items;
                var eligible=scenario is "startup-success" or "startup-stale" or "startup-revoked" ||
                    scenario.StartsWith("startup-committed",StringComparison.Ordinal);
                Check(startupCandidates.Count==(eligible?1:0),"startup candidate selection | "+scenario);
                await app.StartAsync();
                var recovery=app.Services.GetServices<IHostedService>().OfType<CollaborationRestartRecovery>().Single();
                await recovery.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(15));
                var snapshot=collaboration.Get(taskId,child.Id);
                var success=scenario is "startup-success" or "startup-committed";
                var wait=Stopwatch.StartNew();
                while(success && snapshot.Job.State=="Running" && wait.Elapsed<TimeSpan.FromSeconds(15))
                {
                    await Task.Delay(50);
                    snapshot=collaboration.Get(taskId,child.Id);
                }
                var diagnostic=$"{scenario}: state={snapshot.Job.State}; reason={snapshot.Job.Reason}; "+
                    $"steps={string.Join(",",snapshot.Steps.Select(x=>x.Action))}";
                Check(snapshot.Job.State==(success?"AwaitingOwner":"Interrupted") &&
                    snapshot.Job.Reason==(success?"EXACT_REPAIR_APPROVAL_REQUIRED":
                        scenario=="startup-cancelled"?"OWNER_CANCELLED":"PROCESS_INTERRUPTED"),
                    "startup stops or continues exact session | "+diagnostic);
                Check(snapshot.Steps[0].ReferenceId==reviewReference &&
                    snapshot.Steps.Count(x=>x.Action=="ReviewCode")==1 &&
                    snapshot.Steps.Count(x=>x.Action=="RecheckIssue")==1 &&
                    verifier.RecheckCalls==callsBeforeRestart+(scenario=="startup-success"?1:0) &&
                    lead.Calls==(success?2:0),"no duplicate completed work | "+diagnostic);
                using(var db=tasks.Open())
                {
                    var journal=TaskStore.Scalar(db,null,"""
                        SELECT state||':'||CAST(attempts AS TEXT)||':'||COALESCE(receipt_id,'none')
                        FROM engineering_recheck_actions WHERE collaboration_id=@id AND sequence=@seq AND claim_id IS NULL
                        """,("@id",child.Id),("@seq",step.Sequence));
                    var expected=committed is not null?"Succeeded:1:"+committed.Id:
                        success?"Succeeded:2:"+snapshot.Steps[1].ReferenceId:
                        scenario=="startup-cancelled"?"Cancelled:1:none":
                        scenario=="startup-exhausted"?"Interrupted:2:none":"Interrupted:1:none";
                    Check(journal==expected,"startup preserves exact receipt/budget | "+diagnostic+"; journal="+journal);
                    Check(TaskStore.Scalar(db,null,"""
                        SELECT CAST(COUNT(*) AS TEXT) FROM engineering_activity WHERE task_id=@task
                        AND kind='IssueStaticRecheckStartupResumed' AND reference_id=@id AND reference_sequence=@seq
                        AND agent_id='Host'
                        """,("@task",taskId),("@id",child.Id),("@seq",step.Sequence))==
                            (success||scenario=="startup-limit"?"1":"0"),
                        "durable startup admission is host-owned and bounded | "+diagnostic);
                }
                if(scenario is "startup-committed-stale" or "startup-committed-missing")
                    Reject(()=>collaboration.Resume(taskId,child.Id,request),"RECHECK_BINDING_CHANGED");
                Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
                return checks;
            }
            verifier.FailNextRecheck=true;
            try
            {
                await ((IEngineeringIssueVerifier)verifier).VerifyAdmittedAsync(claim.Input,claim.Model,
                    claim.RemainingAttempts,()=>verification.BeginAttempt(taskId,claim),CancellationToken.None);
                throw new Exception("Transient failure fixture was not invoked.");
            }
            catch(StoreFailure error) when(error.Code=="LOCAL_MODEL_UNAVAILABLE")
            {collaboration.Finish(taskId,child.Id,"Failed",error.Code);}
            var stopped=collaboration.Get(taskId,child.Id);
            Check(stopped.Job.State=="Interrupted" && stopped.Job.Reason=="RECHECK_RETRY_AVAILABLE" &&
                stopped.Steps.Count==2 && stopped.Steps[0].ReferenceId is not null &&
                stopped.Steps[1].ReferenceId is null,"transient failure retained the original step and review");
            Reject(()=>collaboration.Start(taskId,request,"qwen3.5:4b"),"RECHECK_PENDING");
            models.Set(taskId,"LeadSoftwareEngineer","qwen2.5-coder:14b","qwen3.5:4b");
            Reject(()=>collaboration.Resume(taskId,child.Id,request),"RECHECK_BINDING_CHANGED");
            models.Set(taskId,"LeadSoftwareEngineer","qwen3.5:4b","qwen3.5:4b");
            collaboration.Resume(taskId,child.Id,request);
            var abandoned=verification.ClaimAction(taskId,admission,verifyRequest);
            Check(abandoned.RemainingAttempts==1,"remaining budget survived failure");
            collaboration.Recover();
            collaboration.Recover();
            Check(collaboration.Get(taskId,child.Id).Job.Reason=="PROCESS_INTERRUPTED","idempotent startup reconciliation");
            Check(collaboration.Preview(taskId).CanResume && !collaboration.Preview(taskId).CanStart,
                "interrupted action offers only exact resume");
            Reject(()=>collaboration.Resume(taskId,child.Id,request with {SourceSha256=new string('0',64)}),
                "RESUME_NOT_AVAILABLE");
            Reject(()=>collaboration.Resume(taskId,child.Id,request with {PlanSha256=new string('0',64)}),
                "RESUME_NOT_AVAILABLE");
            Reject(()=>collaboration.Resume(taskId,child.Id,request with {PolicySha256=new string('0',64)}),
                "RESUME_NOT_AVAILABLE");
            using(var db=tasks.Open())
                Check(TaskStore.Scalar(db,null,"""
                    SELECT CAST(attempts AS TEXT) FROM engineering_recheck_actions
                    WHERE collaboration_id=@id AND sequence=@seq AND state='Interrupted' AND claim_id IS NULL
                    """,("@id",child.Id),("@seq",step.Sequence))=="1","abandoned claim preserves persisted attempt");
            // Isolate destructive fault cases using copies of the exact
            // interrupted fixture; do not mutate the primary action history.
            TaskStore Copy(string suffix)
            {
                var copy=new TaskStore(Path.Combine(root,"fault-"+suffix));
                using var source=tasks.Open();using var destination=copy.Open();
                source.BackupDatabase(destination);
                return copy;
            }
            // Mutate only private fault copies; same-source evidence drift
            // must be rejected before reserving another provider response.
            var changedIssue=Copy("issue-binding");
            using(var db=changedIssue.Open())
                TaskStore.Execute(db,null,"""
                    UPDATE engineering_issue_decisions SET rationale=@rationale
                    WHERE task_id=@task AND issue_id=@issue
                    """,("@rationale","Fault fixture changes the original classification evidence."),
                    ("@task",taskId),("@issue",issue.Id));
            Reject(()=>new CollaborationStore(changedIssue).Resume(taskId,child.Id,request),"RECHECK_BINDING_CHANGED");

            var changedReview=Copy("review-binding");
            using(var db=changedReview.Open())
            {
                var oldReview=collaboration.Get(taskId,child.Id).Steps[0].ReferenceId!;
                var newReview=Guid.NewGuid().ToString("N");
                var future=DateTimeOffset.UtcNow.AddDays(1).ToString("O");
                TaskStore.Execute(db,null,"""
                    INSERT INTO lead_reviews(id,task_id,engineering_run_id,source_sha256,plan_sha256,
                        model,state,error_code,created_utc,updated_utc)
                    SELECT @new,task_id,engineering_run_id,source_sha256,plan_sha256,
                        model,state,error_code,@utc,@utc FROM lead_reviews WHERE id=@old
                    """,("@new",newReview),("@old",oldReview),("@utc",future));
                TaskStore.Execute(db,null,"""
                    INSERT INTO lead_review_files(review_id,path,source_sha256,assessment_json)
                    SELECT @new,path,source_sha256,assessment_json FROM lead_review_files WHERE review_id=@old
                    """,("@new",newReview),("@old",oldReview));
            }
            Reject(()=>new CollaborationStore(changedReview).Resume(taskId,child.Id,request),"RECHECK_BINDING_CHANGED");

            var changedChallenge=Copy("challenge-binding");
            using(var db=changedChallenge.Open())
            {
                var messageId=Guid.NewGuid().ToString("N");
                TaskStore.Execute(db,null,"""
                    INSERT INTO engineering_agent_communications(message_id,task_id,run_id,work_item_id,
                        assignment_sequence,from_agent,to_agent,kind,summary,depth,plan_sha256,
                        source_sha256,policy_revision,policy_sha256,created_utc)
                    SELECT @message,task_id,run_id,work_item_id,assignment_sequence,'SoftwareEngineer',
                        'TechnicalLead','FindingChallenged','Fixture changes challenge evidence.',0,
                        plan_sha256,source_sha256,policy_revision,policy_sha256,@utc
                    FROM engineering_agent_communications
                    WHERE task_id=@task AND run_id=@run AND kind='RepairRequested' LIMIT 1
                    """,("@message",messageId),("@task",taskId),("@run",original.Id),
                    ("@utc",DateTimeOffset.UtcNow.ToString("O")));
                TaskStore.Execute(db,null,"""
                    INSERT INTO engineering_issue_challenges(task_id,message_id,issue_id,architecture_choice_sha256)
                    VALUES(@task,@message,@issue,@choice)
                    """,("@task",taskId),("@message",messageId),("@issue",issue.Id),
                    ("@choice",new string('a',64)));
            }
            Reject(()=>new CollaborationStore(changedChallenge).Resume(taskId,child.Id,request),"RECHECK_BINDING_CHANGED");

            var changedSource=Copy("source-binding");
            using(var db=changedSource.Open())
                TaskStore.Execute(db,null,"""
                    UPDATE engineering_run_files SET sha256=@sha WHERE run_id=@run AND path='app.js'
                    """,("@sha",new string('0',64)),("@run",candidate.Job.Id));
            Reject(()=>new CollaborationStore(changedSource).Resume(taskId,child.Id,request),"SOURCE_CHANGED");

            var changedPlan=Copy("plan-binding");
            using(var db=changedPlan.Open())
                TaskStore.Execute(db,null,"""
                    UPDATE implementation_plans SET plan_sha256=@sha WHERE task_id=@task AND revision=@rev
                    """,("@sha",new string('0',64)),("@task",taskId),("@rev",plan.Revision));
            Reject(()=>new CollaborationStore(changedPlan).Resume(taskId,child.Id,request),"STALE_DELEGATION_POLICY");

            var changedPolicy=Copy("policy-binding");
            using(var db=changedPolicy.Open())
                TaskStore.Execute(db,null,"""
                    UPDATE engineering_delegation SET policy_sha256=@sha WHERE task_id=@task AND revision=@rev
                    """,("@sha",new string('0',64)),("@task",taskId),("@rev",policy.Revision));
            Reject(()=>new CollaborationStore(changedPolicy).Resume(taskId,child.Id,request),"DELEGATION_NOT_AUTHORIZED");

            var cancelledTasks=Copy("cancelled");
            var cancelledStore=new CollaborationStore(cancelledTasks);
            var cancelledVerification=new IssueVerificationStore(cancelledTasks);
            cancelledStore.Resume(taskId,child.Id,request);
            var cancelledClaim=cancelledVerification.ClaimAction(taskId,admission,verifyRequest);
            cancelledVerification.BeginAttempt(taskId,cancelledClaim);
            cancelledStore.CancelPendingRecheck(taskId,child.Id);
            using(var db=cancelledTasks.Open())
                Check(TaskStore.Scalar(db,null,"""
                    SELECT state FROM engineering_recheck_actions WHERE collaboration_id=@id AND sequence=@seq
                    AND claim_id IS NULL AND receipt_id IS NULL AND error_code='OWNER_CANCELLED'
                    """,("@id",child.Id),("@seq",step.Sequence))=="Cancelled" &&
                    !cancelledStore.Preview(taskId).CanResume,"explicit cancellation invalidates active claim");
            Reject(()=>cancelledStore.Resume(taskId,child.Id,request),"RESUME_NOT_AVAILABLE");
            Reject(()=>cancelledVerification.RecordClaim(taskId,cancelledClaim,
                new("InsufficientEvidence","A cancelled result must not be recorded.",null,null,null)),"INVALID_STATE");

            var exhaustedTasks=Copy("exhausted");
            var exhaustedStore=new CollaborationStore(exhaustedTasks);
            var exhaustedVerification=new IssueVerificationStore(exhaustedTasks);
            exhaustedStore.Resume(taskId,child.Id,request);
            var exhaustedClaim=exhaustedVerification.ClaimAction(taskId,admission,verifyRequest);
            exhaustedVerification.BeginAttempt(taskId,exhaustedClaim);
            exhaustedStore.Recover();
            Check(!exhaustedStore.Preview(taskId).CanResume,"lost last response cannot reset budget");
            Reject(()=>exhaustedStore.Resume(taskId,child.Id,request),"RESUME_NOT_AVAILABLE");

            var legacyTasks=Copy("legacy");
            using(var db=legacyTasks.Open())
                TaskStore.Execute(db,null,"DELETE FROM engineering_recheck_actions WHERE collaboration_id=@id AND sequence=@seq",
                    ("@id",child.Id),("@seq",step.Sequence));
            var legacyStore=new CollaborationStore(legacyTasks);
            Check(!legacyStore.Preview(taskId).CanResume && !legacyStore.Preview(taskId).CanStart,
                "legacy unbound intent cannot silently acquire fresh budget");
            Reject(()=>legacyStore.Resume(taskId,child.Id,request),"RESUME_NOT_AVAILABLE");

            var revokedTasks=Copy("revoked");
            var revokedStore=new CollaborationStore(revokedTasks);
            new EngineeringDelegationStore(revokedTasks).Revoke(taskId,new ApproveDelegationRequest(
                policy.Revision,policy.PolicySha256,"REVOKE "+policy.PolicySha256));
            Reject(()=>revokedStore.Resume(taskId,child.Id,request),"DELEGATION_NOT_AUTHORIZED");

            collaboration.Resume(taskId,child.Id,request);
            var remaining=verification.ClaimAction(taskId,admission,verifyRequest);
            Reject(()=>verification.BeginAttempt(taskId,abandoned),"RECHECK_ATTEMPTS_UNAVAILABLE");
            var assessment=await ((IEngineeringIssueVerifier)verifier).VerifyAdmittedAsync(remaining.Input,remaining.Model,
                remaining.RemainingAttempts,()=>verification.BeginAttempt(taskId,remaining),CancellationToken.None);
            // A response exists but its persistence transaction fails:
            // neither a partial success receipt nor a linked step survives.
            using(var db=tasks.Open())
                TaskStore.Execute(db,null,"""
                    CREATE TRIGGER fixture_recheck_receipt_failure
                    BEFORE UPDATE OF reference_id ON engineering_collaboration_steps
                    WHEN NEW.action='RecheckIssue'
                    BEGIN SELECT RAISE(ABORT,'fixture recheck receipt failure'); END
                    """);
            try
            {
                verification.RecordClaim(taskId,remaining,assessment);
                throw new Exception("Expected recheck receipt-link failure");
            }
            catch(SqliteException error){Check(error.SqliteErrorCode==19,"fault after model response before receipt commit");}
            using(var db=tasks.Open())
            {
                Check(TaskStore.Scalar(db,null,"""
                    SELECT CAST(COUNT(*) AS TEXT) FROM engineering_issue_verifications
                    WHERE task_id=@task AND candidate_run_id=@run
                    """,("@task",taskId),("@run",candidate.Job.Id))=="0" &&
                    collaboration.Get(taskId,child.Id).Steps[1].ReferenceId is null &&
                    TaskStore.Scalar(db,null,"""
                        SELECT state FROM engineering_recheck_actions
                        WHERE collaboration_id=@id AND sequence=@seq
                        """,("@id",child.Id),("@seq",step.Sequence))=="Running",
                    "failed response commit leaves no receipt, link or false completion");
                TaskStore.Execute(db,null,"DROP TRIGGER fixture_recheck_receipt_failure");
            }
            var receipt=verification.RecordClaim(taskId,remaining,assessment);
            using(var db=tasks.Open())
                Check(TaskStore.Scalar(db,null,"""
                    SELECT receipt_id FROM engineering_recheck_actions
                    WHERE collaboration_id=@id AND sequence=@seq AND state='Succeeded' AND attempts=2 AND claim_id IS NULL
                    """,("@id",child.Id),("@seq",step.Sequence))==receipt.Id,"actual atomic receipt and lifetime budget");
            collaboration.Recover();
            collaboration.Resume(taskId,child.Id,request);
            var after=collaboration.Prepare(taskId,child.Id);
            Check(after.Steps[1].ReferenceId==receipt.Id && after.Steps[0].ReferenceId==stopped.Steps[0].ReferenceId &&
                !after.AllowedActions.Contains("RecheckIssue"),"completed work is not rediscovered or replayed");
            Reject(()=>verification.RecordClaim(taskId,remaining,assessment),"INVALID_STATE");
            Console.WriteLine($"R2 scenario {scenario}: PASS {checks} checks");
            return checks;
        }
        finally
        {
            if(app is not null){await app.StopAsync();await app.DisposeAsync();}
            try{Directory.Delete(root,true);}catch(IOException){}
        }
    }
}
