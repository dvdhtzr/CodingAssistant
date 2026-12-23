// Runs one simple web check in a new container and removes that container again.
// This file decides nothing about permission. Its only caller today runs hand-written samples.
import {spawn} from 'node:child_process';
import {createHash} from 'node:crypto';
import {pilotHostTools,assertPilotContainerOwned} from './windows_pilot_lifecycle_qualification.mjs';
import {reservePilotAttempt,readPilotAttempt,readArchivedPilotAttempt} from './static_web_pilot_attempt_journal.mjs';
import {REPORT_LIMIT,parseSimpleWebReport} from './simple_web_report.mjs';

const LABEL='codingassistant.static-web-pilot-qualification';
const STAGES=['Reserved','Creating','Created','Audited','Starting','Exited','CleanupPending','Cleaned'];
const OUTPUT_LIMIT=REPORT_LIMIT+4096,DEADLINE_MS=180000;
const digest=x=>typeof x==='string'&&/^[a-f0-9]{64}$/.test(x);
const equal=(a,b)=>JSON.stringify(a)===JSON.stringify(b);
const fail=code=>{throw Error(code);};
export const reasonOf=e=>/^[A-Z_]{3,90}$/.test(e?.message??'')?e.message:'SIMPLE_WEB_RUN_BLOCKED';

export function parseSimpleWebStream(raw,binding,list){
  if(typeof raw!=='string'||raw.length>OUTPUT_LIMIT)fail('SIMPLE_WEB_STREAM_INVALID');
  const lines=raw.trimEnd().split(/\r?\n/),report=parseSimpleWebReport(lines.pop(),binding,list);
  const stages=report.status==='BUILD_FAILED'?['START','SECURITY','BUILD','COMPLETE']:
    ['START','SECURITY','BUILD','SANDBOX','TESTS','COMPLETE'];
  if(report.status==='VERIFICATION_BLOCKED')fail('SIMPLE_WEB_CHECK_INCOMPLETE');
  if(!equal(lines,stages.map(stage=>JSON.stringify({kind:'progress',stage}))))fail('SIMPLE_WEB_STREAM_INVALID');
  return report;
}
// Resolves only when Docker's own process has really ended. If that cannot be confirmed, closed is false,
// and the attempt stays open for an explicit recovery.
export function attachContainer(dockerExe,id,source,env,signal,onStage=()=>{}){
  return new Promise(resolve=>{
    let child,closed=false,stopped=false,failed=false,size=0,text='',seen=0,timer,killTimer;
    const finish=value=>{clearTimeout(timer);clearTimeout(killTimer);signal?.removeEventListener('abort',stop);resolve(value);};
    function stop(){
      if(closed||stopped)return;
      stopped=true;child?.kill('SIGKILL');
      killTimer=setTimeout(()=>finish({closed:false,status:null,stdout:'',interrupted:true}),10000);
    }
    const broken=()=>{failed=true;stop();};
    if(signal?.aborted){finish({closed:true,status:null,stdout:'',interrupted:true});return;}
    try{child=spawn(dockerExe,['start','-a','-i',id],{env,windowsHide:true,shell:false,stdio:['pipe','pipe','pipe']});}
    catch{finish({closed:true,status:null,stdout:'',interrupted:false});return;}
    child.once('error',broken);child.stdin.on('error',broken);
    child.stderr.on('data',chunk=>{size+=chunk.length;if(size>OUTPUT_LIMIT)broken();});
    child.stdout.setEncoding('utf8');
    child.stdout.on('data',chunk=>{
      size+=chunk.length;if(size>OUTPUT_LIMIT){broken();return;}
      text+=chunk;
      for(let end;(end=text.indexOf('\n',seen))>=0;seen=end+1){
        const stage=/^\{"kind":"progress","stage":"([A-Z]{4,10})"\}$/.exec(text.slice(seen,end))?.[1];
        if(stage)onStage(stage);
      }
    });
    child.once('close',(code,by)=>{
      closed=true;finish({closed:true,status:failed||by?null:code,stdout:failed||stopped?'':text,interrupted:stopped});
    });
    timer=setTimeout(stop,DEADLINE_MS);
    signal?.addEventListener('abort',stop,{once:true});
    child.stdin.end(source,'utf8');
  });
}
export async function runInContainer({transport,policy,root,engineId,docker,attach,signal}){
  const {binding,source,list}=transport,{attemptId}=binding,host=pilotHostTools(docker);
  const result={schemaVersion:1,status:'VERIFICATION_BLOCKED',binding,engineId,containerId:null,configurationAudited:false,
    containerRemoved:false,cleanupDebt:false,journalSha256:null,report:null,reason:null,
    executionEnabled:false,runtimeQualified:false,generatedArtifactVerified:false};
  const identity={...policy.identity(attemptId),engineId,candidateSha256:binding.candidateSha256,archiveSha256:binding.archiveSha256};
  const sameEngine=()=>{if(host.engine()!==engineId)fail('PILOT_ENGINE_CHANGED');};
  const notStopped=()=>{if(signal?.aborted)fail('SIMPLE_WEB_RUN_CANCELLED');};
  let journal,id=null,attached=false,ended=false,report=null;
  try{
    notStopped();
    if(binding.policySha256!==policy.policySha256||binding.adapterSha256!==policy.descriptor.adapterSha256||
      binding.evaluatorSha256!==policy.descriptor.evaluatorSha256)fail('SIMPLE_WEB_BINDING_CHANGED');
    if(readPilotAttempt(root)||host.list('label='+LABEL)!=='')fail('PILOT_PRIOR_CLEANUP_REQUIRED');
    sameEngine();
    journal=reservePilotAttempt(root,identity);
    if(host.list('label='+LABEL)!==''||host.list('name=^/'+identity.name+'$')!=='')fail('PILOT_PRIOR_CLEANUP_REQUIRED');
    notStopped();
    journal.advance('Creating');
    const created=host.query(policy.createArgs(attemptId),30000);
    if(!digest(created))fail('PILOT_CONTAINER_ID_INVALID');
    id=result.containerId=created;journal.advance('Created',id);
    policy.audit(attemptId,id,host.inspect(id));journal.advance('Audited');
    sameEngine();policy.audit(attemptId,id,host.inspect(id));result.configurationAudited=true;
    notStopped();
    journal.advance('Starting');attached=true;
    const child=await attach(id,source,signal);
    ended=child?.closed===true;
    if(!ended)fail('SIMPLE_WEB_ATTACH_UNCONFIRMED');
    notStopped();if(child.interrupted)fail('SIMPLE_WEB_RUN_TOO_LONG');
    sameEngine();
    const actual=host.inspect(id);assertPilotContainerOwned(identity,id,actual);
    if(child.status!==0||actual.State?.Running!==false||actual.State?.Status!=='exited'||actual.State?.ExitCode!==0)
      fail('PILOT_GUEST_EXIT_UNCONFIRMED');
    journal.advance('Exited');
    report=parseSimpleWebStream(child.stdout,binding,list);
  }catch(e){result.reason=reasonOf(e);}
  if(journal)try{
    if(attached&&!ended)fail('SIMPLE_WEB_ATTACH_UNCONFIRMED');
    if(journal.current.stage==='Reserved'){journal.advance('CleanupPending');journal.advance('Cleaned');journal.archive();}
    else{
      // Remove only the exact container of this attempt. Without its id, nothing is guessed.
      if(!id||journal.current.containerId!==id)fail('PILOT_CREATE_OUTCOME_UNCERTAIN');
      sameEngine();
      if(host.list('name=^/'+identity.name+'$')!==id)fail('PILOT_CONTAINER_OWNERSHIP_MISMATCH');
      assertPilotContainerOwned(identity,id,host.inspect(id));
      journal.advance('CleanupPending');host.query(['rm','-f',id],15000);sameEngine();
      if(host.list('id='+id)!==''||host.list('label='+LABEL)!=='')fail('PILOT_CLEANUP_UNCONFIRMED');
      journal.advance('Cleaned');journal.archive();result.containerRemoved=true;
    }
  }catch(e){result.reason=reasonOf(e);result.cleanupDebt=true;}
  if(!result.reason&&report)try{
    const archive=readArchivedPilotAttempt(root,attemptId);
    if(!equal(archive.identity,identity)||!equal(archive.events.map(e=>e.stage),STAGES)||archive.recoveryClaimed||
      archive.events.at(-1).containerId!==id)fail('SIMPLE_WEB_JOURNAL_CHANGED');
    result.journalSha256=createHash('sha256').update(JSON.stringify(archive)).digest('hex');
    result.report=report;result.status=report.status;
  }catch(e){result.reason=reasonOf(e);}
  return result;
}
