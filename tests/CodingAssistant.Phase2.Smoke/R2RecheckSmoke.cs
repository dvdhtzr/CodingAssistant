using System.Diagnostics;
using CodingAssistant.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

internal static class R2RecheckSmoke
{
    internal static async Task RunAsync()
    {
        var elapsed=Stopwatch.StartNew();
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
            app=ApiHost.Build([],new ApiSettings(root,
                "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","http://127.0.0.1:0"),
                projectModelOverride:new Phase2DraftModel(),
                interviewModelOverride:new Phase2RejectUnexpectedInterview(),
                catalogOverride:new Phase2Catalog(),
                architectureAdvisorOverride:new Phase2Advisor(),
                implementationPlannerOverride:new Phase2TechnicalLeadPlanner(),
                engineeringModelOverride:new Phase4EngineeringModel(),
                qaReviewerOverride:new Phase5QaModel(),
                leadReviewerOverride:new AetLeadReviewFixture(),
                issueVerifierOverride:verifier,collaborationLeadOverride:lead,sourceSmokeOverride:new AetSmokeFixture());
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
                0,plan.PlanSha256,["ScheduleWork","ReviewCode","ReviewAcceptance","RequestRepair","SendMessage"]));
            policy=delegation.Approve(taskId,new ApproveDelegationRequest(
                policy.Revision,policy.PolicySha256,"APPROVE "+policy.PolicySha256));
            StartCollaborationRequest Request(string runId,string sourceHash)
                =>new(runId,sourceHash,plan.PlanSha256,policy.Revision,policy.PolicySha256);
            var parent=collaboration.Start(taskId,Request(original.Id,baseHash),"qwen3.5:4b");

            // Complete the actual review and issue decision using production
            // stores. Direct invocation exposes original admission stack
            // traces instead of hiding them behind a stopped job summary.
            void CompleteReview(CollaborationRun job,EngineeringRunSnapshot snapshot)
            {
                var step=collaboration.RecordMandatoryReview(taskId,job.Id,
                    CollaborationStore.MandatoryReview(collaboration.Prepare(taskId,job.Id))!);
                var review=reviews.Start(taskId,snapshot,plan,"qwen3.5:4b",new(job.Id,step.Sequence));
                foreach(var file in snapshot.Files)
                {
                    var report=file.Path=="app.js"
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
            var issue=new EngineeringIssueStore(tasks).Read(taskId,original.Id).Issues.Single();
            var classify=collaboration.Record(taskId,parent.Id,new CollaborationDecision(
                "ClassifyIssue","The actual source concern needs a scoped correction.",issue.Id,"ImplementationDefect"));
            new EngineeringIssueStore(tasks).Decide(new(taskId,original.Id,baseHash,"TechnicalLead",
                policy.Revision,policy.PolicySha256),new(issue.Id,0,issue.References.Last().ReviewId,
                    "ImplementationDefect",classify.Rationale),new(parent.Id,classify.Sequence));
            var repairStep=collaboration.Record(taskId,parent.Id,new CollaborationDecision(
                "RequestOwnerRepair","Request exact scoped repair for the confirmed finding.",issue.Id));
            var proposal=proposals.Propose(taskId,new(null,issue.References.Last().ReviewId),
                new(parent.Id,repairStep.Sequence),issue.Id);
            collaboration.Finish(taskId,parent.Id,"AwaitingOwner","EXACT_REPAIR_APPROVAL_REQUIRED");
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
            collaboration.Resume(taskId,child.Id,request);
            var remaining=verification.ClaimAction(taskId,admission,verifyRequest);
            Reject(()=>verification.BeginAttempt(taskId,abandoned),"RECHECK_ATTEMPTS_UNAVAILABLE");
            var assessment=await ((IEngineeringIssueVerifier)verifier).VerifyAdmittedAsync(remaining.Input,remaining.Model,
                remaining.RemainingAttempts,()=>verification.BeginAttempt(taskId,remaining),CancellationToken.None);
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
            Console.WriteLine($"R2 RECHECK FOCUSED PASS | {checks} checks | {elapsed.Elapsed.TotalSeconds:F2}s");
        }
        finally
        {
            if(app is not null){await app.StopAsync();await app.DisposeAsync();}
            try{Directory.Delete(root,true);}catch(IOException){}
        }
    }
}
