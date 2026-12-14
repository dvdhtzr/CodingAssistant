import test from 'node:test';
import assert from 'node:assert/strict';
import {floorFilter,floorHandoffs,currentMessages,roleAssignments} from '../src/product/floorModel.ts';
import type {Activity} from '../src/product/model.ts';
import type {Run,Message} from '../src/product/engineeringModel.ts';

const event:Activity={sequence:1,actor:'Host',kind:'TaskAssignment',category:'Engineering',origin:'HostObservation',label:'Saved',createdUtc:'2026-12-12T12:00:00Z'};
test('terminal filters preserve all and distinguish recorded metadata',()=>{
  assert.equal(floorFilter(event,'All'),true);
  assert.equal(floorFilter(event,'Team'),false);
  assert.equal(floorFilter(event,'Engineering'),true);
  assert.equal(floorFilter(event,'Diagnostics'),false);
  assert.equal(floorFilter({...event,category:'Team'},'Team'),true);
  assert.equal(floorFilter({...event,category:'Diagnostics'},'Diagnostics'),true);
  assert.equal(floorFilter({...event,category:'System'},'All'),true);
  assert.equal(floorFilter({...event,actor:'SoftwareEngineer',kind:'Unknown',category:'Unknown'},'Team'),false);
});
test('floor never joins different run, plan or work item; latest assignment wins',()=>{
  const run={run:{id:'run',planSha256:'plan',state:'Running'},tasks:[{id:'task',state:'Running',title:'Implement'},{id:'done',state:'Completed',title:'Saved'}]} as Run;
  const message={sequence:1,runId:'run',planSha256:'plan',workItemId:'task',kind:'TaskAssignment',fromAgent:'TechnicalLead',toAgent:'SoftwareEngineer'} as Message;
  const input=[{...message,runId:'old'},{...message,planSha256:'old'},{...message,workItemId:'other'},message,{...message,sequence:2,toAgent:'QaEngineer'}];
  assert.equal(currentMessages(run,input).length,2);
  assert.deepEqual(roleAssignments(run,input,'SoftwareEngineer'),[]);
  assert.equal(roleAssignments(run,input,'QaEngineer')[0]?.title,'Implement');
  assert.deepEqual(currentMessages(null,input),[]);
});

test('shared Observatory edge projection requires exact explicit metadata and rejects duplicate or conflicting rows',()=>{
  const handoff:Activity={...event,actor:'TechnicalLead',toActor:'SoftwareEngineer',referenceType:'EngineeringRun',referenceId:'a'.repeat(32)};
  assert.equal(floorHandoffs([handoff])[0]?.edge.from,'TechnicalLead');
  assert.equal(floorHandoffs([handoff])[0]?.edge.to,'SoftwareEngineer');
  assert.equal(floorHandoffs([{...handoff,origin:'AgentProposal'}])[0]?.edge.classification,'recorded-proposal');
  for(const bad of [{...handoff,toActor:null},{...handoff,referenceId:null},{...handoff,toActor:'TechnicalLead'},{...handoff,actor:'Unknown'},{...handoff,kind:'JobSucceeded'},{...handoff,origin:'Unknown'}])assert.equal(floorHandoffs([bad]).length,0);
  assert.equal(floorHandoffs([handoff,{...handoff,toActor:'QaEngineer'}]).length,0);
});
