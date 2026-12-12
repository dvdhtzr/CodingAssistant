import {currentDecision,requiredTopics,type Interview,type Decision,type Plan, type planReadView} from './planningModel.ts';
import {boundRun,resumable,sameSource,type Run,type Delivery} from './engineeringModel.ts';
import {currentReview,type Review,type deliveryDetails} from './qualityModel.ts';
import type {Destination} from './model.ts';

export type JourneyStage='discovery'|'requirements'|'architecture'|'plan'|'implementation'|'review'|'recovery'|'delivery';
export type JourneyStatus='waiting'|'uncertain'|'blocked'|'ready'|'owner-action'|'running'|'stopped'|'failed';
export type JourneyAction='refresh'|'begin-discovery'|'answer-question'|'draft-specification'|'approve-specification'|
  'request-architecture'|'review-architecture'|'generate-plan'|'approve-plan'|'start-source'|'resume-source'|
  'inspect-run'|'start-lead-review'|'start-qa-review'|'inspect-review'|'inspect-recovery'|'inspect-delivery';
export type JourneyState={
  stage:JourneyStage; status:JourneyStatus; destination:Destination;
  role:string; reason:string; action:JourneyAction|null; topic?:string;
};
type PlanningRead=ReturnType<typeof planReadView>;
type Details=ReturnType<typeof deliveryDetails>;
type ReadyEvidence={
  projectId:string; interview:Interview; decisions:readonly Decision[]; planning:PlanningRead;
  run:Run|null; delivery:Delivery; details:Details; lead:Review|null; qa:Review|null;
};
export type JourneyEvidence=
  | {kind:'loading'|'read-error'|'mutation-uncertain';projectId:string}
  | ({kind:'ready'}&ReadyEvidence);

// Presentation only: the returned action is a recommendation, never admission.
// Callers must obtain a fresh, project-scoped, validated readback. An incomplete
// recovery projection must never be interpreted as no outstanding recovery.
function state(stage:JourneyStage,status:JourneyStatus,destination:Destination,role:string,reason:string,
  action:JourneyAction|null=null,topic?:string):JourneyState {
  return {stage,status,destination,role,reason,action,...(topic?{topic}:{})};
}
function uncertain(reason:string):JourneyState {
  return state('discovery','uncertain','home','Engineering team',reason,'refresh');
}
function currentPlan(plan:Plan|null,interview:Interview,architecture:PlanningRead['architecture']):boolean {
  const spec=interview.specification;
  return !!plan&&!!spec&&spec.status==='Approved'&&plan.current&&
    plan.specificationVersion===spec.version&&plan.specificationSha256===spec.sha256&&
    architecture.readyForSourceGeneration&&architecture.architectureSha256===plan.architectureSha256;
}
function validArchitecture(decisions:readonly Decision[],interview:Interview,architecture:PlanningRead['architecture']):boolean {
  if(!architecture.readyForSourceGeneration)return true;
  return requiredTopics.every(topic=>{
    const choice=architecture.approvedChoices.find(c=>c.topic===topic);
    return !!choice&&decisions.some(d=>d.topic===topic&&currentDecision(d,interview.specification)&&d.status==='Approved'&&
      d.revision===choice.revision&&d.proposalSha256===choice.proposalSha256&&d.selectedOptionId===choice.selectedOptionId);
  });
}
function reviewState(kind:'lead'|'qa',review:Review|null,run:Run,delivery:Delivery):JourneyState|null {
  const role=kind==='lead'?'Lead Software Engineer':'QA Engineer';
  if(review&&!currentReview(review,run,delivery)) {
    if(review.state==='Running'||review.current)return uncertain('The saved review and current source bindings disagree. Refresh before continuing.');
    // A historical review is not evidence for the current source.
    review=null;
  }
  if(!review)return state('review','owner-action','quality',role,
    'Current source is saved. Request an independent static review of this exact source and lineage.',
    kind==='lead'?'start-lead-review':'start-qa-review');
  if(review.state==='Running')return state('review','running','quality',role,'The Host reports an independent review running.');
  if(review.state==='Failed')return state('review','failed','quality',role,'The saved review failed: '+(review.errorCode??'reason not recorded')+'. Inspect the saved outcome before retrying.','inspect-review');
  if(review.state==='Interrupted'||review.state==='Cancelled')return state('review','stopped','quality',role,
    'The independent review is '+review.state.toLowerCase()+'. Inspect the saved outcome before a new admission.','inspect-review');
  if(review.state!=='Reviewed')return uncertain('Unknown independent review state.');
  return null;
}

export function deriveJourney(projectId:string,evidence:JourneyEvidence):JourneyState {
  if(evidence.projectId!==projectId)return uncertain('Saved state belongs to a different project.');
  if(evidence.kind==='loading')return state('discovery','waiting','home','Engineering team','Reading saved project state.');
  if(evidence.kind==='read-error')return uncertain('Saved state could not be read. Refresh before continuing.');
  if(evidence.kind==='mutation-uncertain')return uncertain('The previous operation outcome is unconfirmed. Reconcile the exact saved operation; do not retry it.');
  // Explicit guard keeps the union narrow and fails closed for unexpected callers.
  if(evidence.kind!=='ready')return uncertain('Unknown readback state.');
  const {interview,decisions,planning,run,delivery,details,lead,qa}=evidence;
  const spec=interview.specification,plan=planning.plan,architecture=planning.architecture;
  if(interview.projectId!==projectId||delivery.projectId!==projectId||decisions.some(d=>d.projectId!==projectId)||
    (plan&&plan.projectId!==projectId)||(run&&run.run.projectId!==projectId)||
    (lead&&lead.projectId!==projectId)||(qa&&qa.projectId!==projectId))
    return uncertain('Project identities in saved records do not agree.');
  if(!validArchitecture(decisions,interview,architecture)||
    (plan?.current&&!currentPlan(plan,interview,architecture)))
    return uncertain('Saved specification, architecture or plan bindings do not agree.');
  if((run&&delivery.runId!==run.run.id)||(!run&&delivery.runId!==null))
    return uncertain('Engineering and delivery readbacks do not identify the same run.');
  if(run?.run.state==='Running') {
    if(!boundRun(run,plan))return uncertain('Active engineering run does not match the current approved plan.');
    return state('implementation','running','engineering','Software Engineer','The Host reports source-only work running.');
  }
  if(lead?.state==='Running'||qa?.state==='Running') {
    if(!run||!boundRun(run,plan)||!sameSource(run,delivery)||!delivery.currentSource)
      return uncertain('Active review is not bound to the current saved source.');
    if(lead?.state==='Running'&&qa?.state==='Running')return uncertain('Multiple independent reviews are reported running. Inspect saved state.');
    return lead?.state==='Running'?reviewState('lead',lead,run,delivery)!:reviewState('qa',qa,run,delivery)!;
  }
  // Retained repair/behavioral jobs take priority over a fresh source/review recommendation.
  const repair=details.repair;
  if(repair?.current&&(repair.openConcerns>0||repair.repairs.some(r=>
    ['Queued','Admitted','Running'].includes(r.jobState)||['Queued','Admitted','Running'].includes(r.recheckState??''))))
    return state('recovery','blocked','quality','Engineering team','Saved repair lineage has unresolved work or concerns. Inspect exact recovery evidence.','inspect-recovery');
  if(details.behavioral?.current&&['Queued','Admitted','Running'].includes(details.behavioral.jobState))
    return state('review','running','quality','Engineering team','The Host reports a behavioral advisory job in progress.');
  if(!spec||spec.status==='Superseded'){
    const answers=interview.messages.filter(m=>m.role==='owner').length;
    if(!interview.messages.length)return state('discovery','ready','conversation','Product Owner','Begin product discovery with the configured local model.','begin-discovery');
    if(interview.readyForSpecification&&answers>0&&!interview.nextTurnIsFinalAnswer)
      return state('requirements','ready','conversation','Product Owner','The saved interview reports readiness to draft requirements.','draft-specification');
    if(answers<13)return state('discovery','owner-action','conversation','Product Owner','The saved conversation needs your answer.','answer-question');
    if(interview.readyForSpecification&&answers>0)return state('requirements','ready','conversation','Product Owner','The saved interview is ready for requirements drafting.','draft-specification');
    return state('discovery','blocked','conversation','Product Owner','No eligible interview turn or specification draft is established. Inspect the saved conversation.','refresh');
  }
  if(spec.status==='Draft')return state('requirements','owner-action','conversation','Product Owner','Review the saved specification and approve its exact version if it is correct.','approve-specification');
  if(!architecture.readyForSourceGeneration){
    const topic=requiredTopics.find(t=>!decisions.some(d=>d.topic===t&&currentDecision(d,spec)&&d.status==='Approved'));
    if(!topic)return state('architecture','blocked','planning','Solution Architect','The Host reports architecture blockers: '+architecture.blockingTopics.join(', ')+'. Inspect saved decisions.','refresh');
    const decision=decisions.find(d=>d.topic===topic&&currentDecision(d,spec)&&d.status==='Proposed');
    return decision?state('architecture','owner-action','planning','Solution Architect','Review the current recommendation and material tradeoffs.','review-architecture',topic):
      state('architecture','ready','planning','Solution Architect','A current approved decision is missing for '+topic+'. Request a recommendation.','request-architecture',topic);
  }
  if(!plan||!plan.current)return state('plan','ready','planning','Technical Lead','Generate a plan bound to the current approved requirements and architecture.','generate-plan');
  if(plan.status==='Proposed')return state('plan','owner-action','planning','Technical Lead','Review and approve the exact implementation plan.','approve-plan');
  if(plan.status!=='Approved')return state('plan','blocked','planning','Technical Lead','No current approved plan is available.','refresh');
  if(!run)return state('implementation','owner-action','engineering','Software Engineer','The approved plan is ready for explicit source-only admission.','start-source');
  if(!boundRun(run,plan))return state('implementation','blocked','engineering','Technical Lead','The retained engineering run belongs to a different plan. Inspect it before any new admission.','inspect-run');
  if(run.run.state==='Interrupted'||run.run.state==='Failed'){
    const status=run.run.state==='Failed'?'failed':'stopped';
    const reason='Source work is '+run.run.state.toLowerCase()+(run.run.errorCode?': '+run.run.errorCode:'')+'.';
    if(/repair/i.test(run.run.phase))return state('recovery',status,'quality','Engineering team',reason+' Inspect exact repair recovery.','inspect-recovery');
    return state('implementation',status,'engineering','Software Engineer',reason+
      (resumable(run,plan)?' The saved prefix is eligible for explicit resume.':' No eligible resume is established; inspect the saved outcome.'),
      resumable(run,plan)?'resume-source':'inspect-run');
  }
  if(run.run.state!=='Generated')return uncertain('Unknown engineering run state.');
  if(!sameSource(run,delivery)||!delivery.currentSource||!delivery.implementationComplete||!delivery.sourceSha256||!delivery.lineageSha256)
    return state('review','blocked','quality','Lead Software Engineer','Current complete source and exact lineage are not established. Refresh saved evidence.','refresh');
  const leadNext=reviewState('lead',lead,run,delivery);
  if(leadNext)return leadNext;
  const qaNext=reviewState('qa',qa,run,delivery);
  if(qaNext)return qaNext;
  // Full issue, proposal, recheck and recovery readbacks are deliberately not yet
  // folded into this core. Do not declare even source-only journey completion
  // or recommend a repair admission from partial evidence.
  return state('recovery','blocked','quality','Engineering team',
    'Both current static reviews are saved. Inspect remaining issue, repair and verification evidence; no runtime or delivery permission is established.','inspect-recovery');
}
