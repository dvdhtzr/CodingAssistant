import test from 'node:test';
import assert from 'node:assert/strict';
import {floorFilter,currentMessages,roleAssignments} from '../src/product/floorModel.ts';
import type {Activity} from '../src/product/model.ts';
import type {Run,Message} from '../src/product/engineeringModel.ts';

const event:Activity={sequence:1,actor:'Host',kind:'TaskAssignment',category:'Engineering',origin:'HostObservation',label:'Saved',createdUtc:'2026-12-12T12:00:00Z'};
test('terminal filters preserve all and distinguish recorded metadata',()=>{
  assert.equal(floorFilter(event,'All'),true);
  assert.equal(floorFilter(event,'Team'),true);
  assert.equal(floorFilter(event,'Engineering'),true);
  assert.equal(floorFilter(event,'Diagnostics'),true);
  assert.equal(floorFilter({...event,actor:'SoftwareEngineer',kind:'Unknown',category:'Unknown'},'Team'),false);
});
test('floor never joins different run, plan or work item; latest assignment wins',()=>{
  const run={run:{id:'run',planSha256:'plan'},tasks:[{id:'task',state:'Running',title:'Implement'},{id:'done',state:'Completed',title:'Saved'}]} as Run;
  const message={sequence:1,runId:'run',planSha256:'plan',workItemId:'task',kind:'TaskAssignment',fromAgent:'TechnicalLead',toAgent:'SoftwareEngineer'} as Message;
  const input=[{...message,runId:'old'},{...message,planSha256:'old'},{...message,workItemId:'other'},message,{...message,sequence:2,toAgent:'QaEngineer'}];
  assert.equal(currentMessages(run,input).length,2);
  assert.deepEqual(roleAssignments(run,input,'SoftwareEngineer'),[]);
  assert.equal(roleAssignments(run,input,'QaEngineer')[0]?.title,'Implement');
  assert.deepEqual(currentMessages(null,input),[]);
});
