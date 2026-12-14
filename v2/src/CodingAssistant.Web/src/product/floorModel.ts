import type {Activity} from './model.ts';
import {boundRun,matchingAssignment,type Message,type Run} from './engineeringModel.ts';
import type {Plan} from './planningModel.ts';
import {recordedWorkflowEdge} from '../observatory/workflow.ts';

export const floorRoles=['ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer'] as const;
export type FloorRole=typeof floorRoles[number];
export type FeedFilter='All'|'Team'|'Engineering'|'Diagnostics';
export function floorFilter(event:Activity,filter:FeedFilter):boolean{
  if(filter==='All')return true;
  // ActivityCatalog has four authoritative categories: Team, Engineering,
  // Diagnostics, System. System and unknown categories remain visible in All.
  return event.category===filter;
}
export function floorHandoffs(events:readonly Activity[]){
  const counts=new Map<number,number>();for(const event of events)counts.set(event.sequence,(counts.get(event.sequence)??0)+1);
  return events.flatMap(event=>{const edge=recordedWorkflowEdge(event,counts.get(event.sequence)!==1);return edge?[{event,edge}]:[];}).sort((a,b)=>a.edge.sequence-b.edge.sequence);
}
// An explicit sender/recipient record, never an inferred adjacency or a dispatch grant.
export function currentMessages(run:Run|null,messages:readonly Message[]):Message[]{
  if(!run)return [];
  return messages.filter(m=>m.runId===run.run.id&&m.planSha256===run.run.planSha256&&run.tasks.some(t=>t.id===m.workItemId));
}
export function roleAssignments(run:Run|null,messages:readonly Message[],role:FloorRole){
  if(!run||run.run.state!=='Running')return [];
  const bound=currentMessages(run,messages);
  return run.tasks.filter(t=>t.state==='Running'&&bound.filter(m=>m.kind==='TaskAssignment'&&m.workItemId===t.id).at(-1)?.toAgent===role);
}

/** Capture the exact readback selected by the owner. A refresh must never
 * replace its task, files, assignments or plan with a newer revision. */
export function captureTask(run:Run,taskId:string,plan:Plan|null,assignments:readonly Message[],proposals:readonly Message[]){
  const task=run.tasks.find(t=>t.id===taskId);
  if(!task)return null;
  const item=boundRun(run,plan)?plan!.outline.tasks.find(t=>t.id===taskId)??null:null;
  return {run,task,item,assignment:matchingAssignment(taskId,run,assignments)??null,
    proposals:currentMessages(run,proposals).filter(m=>m.workItemId===taskId),
    files:run.files.filter(f=>f.lastWorkItemId===taskId)};
}
export type TaskInspection=NonNullable<ReturnType<typeof captureTask>>;
export function taskReadbackStatus(selected:TaskInspection,latest:Run|null,fresh:boolean){
  if(!fresh)return 'Current readback unavailable';
  if(!latest)return 'Not in current run readback';
  return JSON.stringify(selected.run)===JSON.stringify(latest)?'Matches latest saved run snapshot':'Historical snapshot — latest saved run differs';
}
