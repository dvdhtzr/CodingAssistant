import type {Activity} from './model.ts';
import type {Message,Run} from './engineeringModel.ts';

export const floorRoles=['ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer'] as const;
export type FloorRole=typeof floorRoles[number];
export type FeedFilter='All'|'Team'|'Engineering'|'Diagnostics';
const teamKinds=new Set(['SpecificationHandoff','ArchitectureProposalSaved','PlanProposed','PlanApproved','TaskAssignment','TaskCompleted','EngineeringSubpackageStarted','EngineeringSubpackageCompleted','QaReceivedEngineerInspectionEvidence','RepairRunAdmitted','RepairQaRunning','WorkPlanRevised','ClarificationRequested','ClarificationProvided','Recommendation','BlockerRaised','ReviewRequested','FindingRaised','FindingChallenged','RepairRequested','CompletionRequested']);
export function floorFilter(event:Activity,filter:FeedFilter):boolean{
  if(filter==='All')return true;
  if(filter==='Team')return teamKinds.has(event.kind)||event.origin==='AgentProposal';
  if(filter==='Diagnostics')return event.actor==='Host'||event.category==='Diagnostics'||event.category==='Inference'||event.kind==='ObservatoryInvocationObserved';
  return event.category==='Engineering'||event.category==='Source'||event.category==='Verification'||event.category==='Quality'||event.category==='Repair';
}
// An explicit sender/recipient record, never an inferred adjacency or a dispatch grant.
export function currentMessages(run:Run|null,messages:readonly Message[]):Message[]{
  if(!run)return [];
  return messages.filter(m=>m.runId===run.run.id&&m.planSha256===run.run.planSha256&&run.tasks.some(t=>t.id===m.workItemId));
}
export function roleAssignments(run:Run|null,messages:readonly Message[],role:FloorRole){
  if(!run)return [];
  const bound=currentMessages(run,messages);
  return run.tasks.filter(t=>t.state==='Running'&&bound.filter(m=>m.kind==='TaskAssignment'&&m.workItemId===t.id).at(-1)?.toAgent===role);
}
