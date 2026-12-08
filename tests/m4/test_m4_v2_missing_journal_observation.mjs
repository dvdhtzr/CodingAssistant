// Model-free read-only observer controls; no Docker or execution.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {inspectMissingJournal} from '../../tools/m4/v2_missing_journal_observation_bridge.mjs';
const root=fs.mkdtempSync(path.join(fs.realpathSync(os.tmpdir()),'ca-missing-journal-'));
const identity={attemptId:'a'.repeat(32),engineId:'engine-1',policySha256:'b'.repeat(64),
  imageId:'sha256:'+'c'.repeat(64),candidateSha256:'d'.repeat(64),archiveSha256:'e'.repeat(64)};
const policy={policySha256:identity.policySha256,imageId:identity.imageId};
const filters=[];
const host={engine:()=>identity.engineId,list:filter=>{filters.push(filter);return '';}};
const run=(value=identity,overrides={})=>inspectMissingJournal(value,{root,host,policy,...overrides});
try{
  const result=run();
  assert.equal(result.status,'PILOT_MISSING_JOURNAL_RESOURCES_ABSENT');
  assert.equal(result.historicalExecutionKnown,false);
  assert.equal(result.executionEnabled,false);
  assert.equal(result.runtimeQualified,false);
  assert.equal(filters.length,8);
  assert.ok(!Object.hasOwn(result,'containerId'));
  assert.ok(!Object.hasOwn(result,'archiveSha256'));
  for(const name of ['active','ACTIVE','attempt-'+identity.attemptId]){
    const file=path.join(root,name);
    fs.mkdirSync(file);
    try{assert.throws(()=>run(),/PILOT_MISSING_JOURNAL_PRESENT/);}
    finally{fs.rmdirSync(file);}
  }
  for(const filter of [...new Set(filters)]){
    assert.throws(()=>run(identity,{host:{...host,list:x=>x===filter?'owned':''}}),/PILOT_MISSING_JOURNAL_RESOURCE_PRESENT/);
  }
  assert.throws(()=>run(identity,{host:{...host,engine:()=> 'other'}}),/PILOT_ENGINE_CHANGED/);
  assert.throws(()=>run(identity,{policy:{...policy,policySha256:'f'.repeat(64)}}),/PILOT_MISSING_JOURNAL_POLICY_CHANGED/);
  assert.throws(()=>run({...identity,attemptId:'../bad'}));
  assert.throws(()=>run(identity,{root:path.join(root,'absent')}));
  let calls=0;
  assert.throws(()=>run(identity,{host:{...host,engine:()=> ++calls>2?'other':identity.engineId}}),/PILOT_ENGINE_CHANGED/);
  console.log('V2_MISSING_JOURNAL_OBSERVER_CONTROLS_PASS');
}finally{fs.rmSync(root,{recursive:true,force:true});}
