// V2 qualification-only host bridge. Not a public dispatch command.
// Candidate bytes are not accepted on stdin. The pinned owner supplies them over
// a private one-use pipe only after an exact durable claim and Job membership check.
// A malicious process running as the trusted owner is outside the host threat model.
// The frozen lifecycle below is copied verbatim; never edit the historical closure.
import fs from 'node:fs';
import path from 'node:path';
import net from 'node:net';
import {fileURLToPath} from 'node:url';
import {createHash} from 'node:crypto';
import {spawn} from 'node:child_process';
import {pinnedDispatchDocker} from './windows_pinned_dispatch_qualification.mjs';
import {pilotHostTools,pilotLocalRoot,assertPilotContainerOwned} from './windows_pilot_lifecycle_qualification.mjs';
import {readLocalReceipt,readLocalImage} from './static_web_evaluation_host_bridge.mjs';
import {preparePilotPolicy} from './static_web_pilot_policy.mjs';
import {buildQualifiedCandidateBundle} from './static_web_build_qualification.mjs';
import {prepareReviewedCandidateTransport} from './static_web_candidate_transport.mjs';
import {reservePilotAttempt,readPilotAttempt,readArchivedPilotAttempt} from './static_web_pilot_attempt_journal.mjs';
import {parseCandidateDispatchStream} from './static_web_candidate_dispatch.mjs';
import {readDispatchPins} from './static_web_pilot_evidence.mjs';

const fail=code=>{throw Error(code);};
const sha=value=>createHash('sha256').update(value).digest('hex');
const digest=x=>typeof x==='string'&&x.length===64&&/^[a-f0-9]{64}$/.test(x);
const equal=(a,b)=>JSON.stringify(a)===JSON.stringify(b);
const exact=(x,keys)=>x!==null&&typeof x==='object'&&!Array.isArray(x)&&
  Object.keys(x).length===keys.length&&keys.every(k=>Object.hasOwn(x,k));
const label='codingassistant.static-web-pilot-qualification';
const goodStages=['Reserved','Creating','Created','Audited','Starting','Exited','CleanupPending','Cleaned'];
const reason=e=>/^[A-Z_]{3,90}$/.test(e?.message??'')?e.message:'CANDIDATE_DISPATCH_BLOCKED';
const receiptName=/^windows-static-web-[0-9a-f]{12}\.json$/;
const MAX_HANDOFF=4*1024*1024;

function readConnection(){
  const bytes=Buffer.alloc(257);let size=0;
  while(size<bytes.length){const n=fs.readSync(0,bytes,size,bytes.length-size,null);if(!n)break;size+=n;}
  if(size>256)fail('QUALIFICATION_OWNER_CONNECTION_INVALID');
  const value=JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes.subarray(0,size)));
  if(!exact(value,['operation','pipeName'])||value.operation!=='connect-qualification-owner'||
    typeof value.pipeName!=='string'||!/^CodingAssistant-Qualification-[0-9a-f]{32}$/.test(value.pipeName))
    fail('QUALIFICATION_OWNER_CONNECTION_INVALID');
  return value.pipeName;
}

// Three-way bounded handshake: the owner must keep its pipe open until the
// child's acknowledgement has completed and the child receives the final byte.
// Merely reading ACK and closing the server races the Node write callback on Windows.
function receiveOwnerEnvelope(name){
  return new Promise((resolve,reject)=>{
    let settled=false,received=false,ackWritten=false,ownerConfirmed=false,total=0,expected=null,value;
    const chunks=[];
    const socket=net.createConnection({path:'\\\\.\\pipe\\'+name});
    const stop=code=>{
      if(!settled){settled=true;socket.destroy();reject(Error(code));}
    };
    const finish=()=>{
      if(!settled&&ackWritten&&ownerConfirmed){
        settled=true;
        socket.destroy();
        resolve(value);
      }
    };
    socket.setTimeout(60000,()=>stop('QUALIFICATION_OWNER_HANDOFF_TIMEOUT'));
    socket.on('error',()=>stop('QUALIFICATION_OWNER_HANDOFF_IO_FAILED'));
    socket.on('close',()=>stop('QUALIFICATION_OWNER_HANDOFF_PREMATURE_CLOSE'));
    socket.on('end',()=>stop('QUALIFICATION_OWNER_HANDOFF_PREMATURE_END'));
    socket.on('data',chunk=>{
      if(settled)return;
      if(received){
        if(ownerConfirmed||chunk.length!==1||chunk[0]!==2){
          stop('QUALIFICATION_OWNER_HANDOFF_CONFIRMATION_INVALID');return;
        }
        ownerConfirmed=true;
        finish();
        return;
      }
      total+=chunk.length;
      if(total>MAX_HANDOFF+4){stop('QUALIFICATION_OWNER_HANDOFF_FRAME_INVALID');return;}
      chunks.push(chunk);
      if(expected===null&&total>=4){
        const head=Buffer.concat(chunks,total);
        expected=head.readUInt32BE(0);
        if(expected<2||expected>MAX_HANDOFF){stop('QUALIFICATION_OWNER_HANDOFF_FRAME_INVALID');return;}
      }
      if(expected===null||total<expected+4)return;
      if(total!==expected+4){stop('QUALIFICATION_OWNER_HANDOFF_FRAME_INVALID');return;}
      try{
        const bytes=Buffer.concat(chunks,total);
        value=JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes.subarray(4)));
        received=true;
        socket.write(Buffer.from([1]),error=>{
          if(error){stop('QUALIFICATION_OWNER_HANDOFF_ACK_FAILED');return;}
          ackWritten=true;
          finish();
        });
      }catch{stop('QUALIFICATION_OWNER_HANDOFF_PAYLOAD_INVALID');}
    });
  });
}

async function dispatchOwnerEnvelope(envelope){
  if(!exact(envelope,['operation','executionPlanSha256','claimReceiptSha256','requestSha256','request','descriptor'])||
    envelope.operation!=='execute-qualification-only'||!digest(envelope.executionPlanSha256)||
    !digest(envelope.claimReceiptSha256)||!digest(envelope.requestSha256)||
    typeof envelope.request!=='string'||Buffer.byteLength(envelope.request)>=3*1024*1024||
    sha(envelope.request)!==envelope.requestSha256||typeof envelope.descriptor!=='string'||
    Buffer.byteLength(envelope.descriptor)>16000)fail('QUALIFICATION_OWNER_ENVELOPE_INVALID');
  const {transport,policy,root,engineId,docker,env}=prepareOwnerTransport(envelope.request,envelope.descriptor);
  const result=await executeTransport({transport,policy,root,engineId,docker,
    attach:(id,source,token)=>pinnedAttach(id,source,env,token)});
  return {executionPlanSha256:envelope.executionPlanSha256,claimReceiptSha256:envelope.claimReceiptSha256,result};
}

// Identical read-only reconstruction for probe and dispatch; no lifecycle call here.
function prepareOwnerTransport(requestJson,descriptorJson){
  const request=JSON.parse(requestJson),reserved=JSON.parse(descriptorJson);
  if(!exact(request,['operation','trustedReceiptName','receiptNames','currentScope','criteria','reviewedContract','archiveBase64','selection'])||
    request.operation!=='prepare-candidate-transport'||typeof request.trustedReceiptName!=='string'||
    !receiptName.test(request.trustedReceiptName)||
    !Array.isArray(request.receiptNames)||request.receiptNames.length!==7||
    new Set([request.trustedReceiptName,...request.receiptNames]).size!==8||
    !request.receiptNames.every(x=>typeof x==='string'&&receiptName.test(x))||
    typeof request.archiveBase64!=='string'||request.archiveBase64.length>2800000||
    !/^[A-Za-z0-9+/]+={0,2}$/.test(request.archiveBase64))fail('CANDIDATE_TRANSPORT_REQUEST_INVALID');
  const archive=Buffer.from(request.archiveBase64,'base64');
  if(archive.length>2*1024*1024||archive.toString('base64')!==request.archiveBase64)
    fail('CANDIDATE_TRANSPORT_REQUEST_INVALID');
  const env=process.env,root=pilotLocalRoot(env),docker=pinnedDispatchDocker(env);
  const host=pilotHostTools(docker),engineId=host.engine();
  if(readPilotAttempt(root)!==null||host.list('label='+label)!=='')fail('PILOT_PRIOR_CLEANUP_REQUIRED');
  const imageMetadata=readLocalImage({env,docker});
  const [working,negatives,interruptions,boundary,build,dispatch,pinnedInterruptions]=request.receiptNames.map(name=>readLocalReceipt(name,env));
  const inputs={currentScope:request.currentScope,selection:request.currentScope,archive,criteria:request.criteria,
    reviewedContract:request.reviewedContract,qualificationReport:readLocalReceipt(request.trustedReceiptName,env),
    currentImageMetadata:imageMetadata};
  const pins=readDispatchPins(env);
  const transport=prepareReviewedCandidateTransport(inputs,
    {working,negatives,interruptions,boundary,build,dispatch,pinnedInterruptions,imageMetadata,engineId,root},request.selection,pins);
  const bundle=buildQualifiedCandidateBundle(),policy=preparePilotPolicy(imageMetadata,bundle.adapterSha256,bundle.evaluatorSha256);
  if(!equal(transport.descriptor,reserved)||JSON.stringify(transport.descriptor)!==descriptorJson||
    engineId!==reserved.engineId||policy.policySha256!==reserved.policySha256||
    host.engine()!==engineId||host.list('label='+label)!==''||readPilotAttempt(root)!==null)
    fail('CANDIDATE_DISPATCH_BINDING_CHANGED');
  return {transport,policy,root,engineId,docker,env};
}

function probeOwnerTransport(envelope){
  if(!exact(envelope,['operation','requestSha256','request','descriptor'])||
    envelope.operation!=='probe-qualification-transport'||!digest(envelope.requestSha256)||
    typeof envelope.request!=='string'||Buffer.byteLength(envelope.request)>=3*1024*1024||
    sha(envelope.request)!==envelope.requestSha256||typeof envelope.descriptor!=='string'||
    Buffer.byteLength(envelope.descriptor)>16000)fail('QUALIFICATION_OWNER_ENVELOPE_INVALID');
  prepareOwnerTransport(envelope.request,envelope.descriptor);
  return {status:'QUALIFICATION_TRANSPORT_PROBED',requestSha256:envelope.requestSha256,
    descriptorSha256:sha(envelope.descriptor),executionEnabled:false};
}

// BEGIN FROZEN LIFECYCLE COPY
function requireBinary(file,hash,base){
  if(typeof file!=='string'||!path.isAbsolute(file)||!digest(hash)||
    path.basename(file).toLowerCase()!==base)fail('PILOT_DISPATCH_PIN_REQUIRED');
  try{
    if(!fs.lstatSync(file).isFile()||fs.realpathSync(file).toLowerCase()!==path.resolve(file).toLowerCase()||
      sha(fs.readFileSync(file))!==hash)fail('PILOT_DISPATCH_PIN_CHANGED');
  }catch{fail('PILOT_DISPATCH_PIN_CHANGED');}
}
// Track the actual Docker attach child through 'close' (process exit
// and stdio closed), not simply a request to kill it. If close cannot
// be confirmed the journal remains active; do not remove/replay work
// while the attach request may still be in flight.
async function pinnedAttach(id,source,env,signal,{holdInputOpen=false}={}){
  if(process.platform!=='win32'||env.DOCKER_HOST||env.DOCKER_CONTEXT||!digest(id))
    fail('PILOT_LOCAL_WINDOWS_ONLY');
  const check=()=>{
    requireBinary(process.execPath,env.CA_PILOT_NODE_SHA256,'node.exe');
    requireBinary(env.CA_PILOT_DOCKER_EXE,env.CA_PILOT_DOCKER_SHA256,'docker.exe');
  };
  check();
  if(signal?.aborted)return {closed:true,status:null,stdout:'',interrupted:true};
  const result=await new Promise(resolve=>{
    let child,settled=false,closed=false,interrupted=false,failed=false,total=0;
    let deadline,killDeadline;
    const chunks=[];
    const finish=value=>{
      if(settled)return;
      settled=true;clearTimeout(deadline);clearTimeout(killDeadline);
      signal?.removeEventListener('abort',stop);
      resolve(value);
    };
    function stop(){
      if(settled||closed||interrupted)return;
      interrupted=true;
      try{child.kill('SIGKILL');}catch{}
      killDeadline=setTimeout(()=>finish({closed:false,status:null,stdout:'',interrupted:true}),10000);
    }
    try{
      child=spawn(env.CA_PILOT_DOCKER_EXE,['start','-a','-i',id],
        {env,windowsHide:true,shell:false,stdio:['pipe','pipe','pipe']});
      child.once('error',()=>{failed=true;stop();});
      child.stdout.on('data',chunk=>{
        total+=chunk.length;
        if(total>32000){failed=true;stop();return;}
        chunks.push(chunk);
      });
      child.stderr.on('data',chunk=>{total+=chunk.length;if(total>65536){failed=true;stop();}});
      child.stdin.on('error',()=>{failed=true;stop();});
      child.once('close',(code,exitSignal)=>{
        closed=true;finish({closed:true,status:failed||exitSignal?null:code,
          stdout:failed||interrupted?'':Buffer.concat(chunks).toString('utf8'),interrupted});
      });
      deadline=setTimeout(stop,180000);
      signal?.addEventListener('abort',stop,{once:true});
      if(signal?.aborted)stop();
      else if(!holdInputOpen)child.stdin.end(source,'utf8');
      // Crash-only frozen control: no guest program bytes or EOF. The
      // exact audited container waits for stdin, keeping the real
      // Docker attach process observable. Deadline/cleanup still apply.
    }catch{
      // Spawn failed before a child was returned, or stdio setup failed.
      if(!child)finish({closed:true,status:null,stdout:'',interrupted:false});
      else{failed=true;stop();}
    }
  });
  // Preserve unconfirmed close even if the subsequent pin check fails.
  if(!result.closed)return result;
  try{check();}catch{return {...result,status:null,stdout:''};}
  return result;
}

async function executeTransport({transport,policy,root,engineId,docker,attach,signal}){
  const {expected,source}=transport;
  const attemptId=expected.attemptId;
  const result={schemaVersion:1,stage:'AET-8-candidate-dispatch-lifecycle',status:'VERIFICATION_BLOCKED',
    attemptId,engineId,policySha256:policy.policySha256,transportSha256:sha(source),
    configurationAudited:false,attachClosed:false,containerRemoved:false,cleanupDebt:false,
    archiveSha256:null,observations:null,reason:null,
    executionEnabled:false,runtimeQualified:false,generatedArtifactVerified:false};
  let journal,id=null,attachStarted=false,attachClosed=false,observed=null;
  const host=pilotHostTools(docker),identity={...policy.identity(attemptId),engineId,
    candidateSha256:expected.candidateSha256,archiveSha256:expected.archiveSha256};
  try{
    if(signal?.aborted)fail('CANDIDATE_DISPATCH_INTERRUPTED');
    if(expected.policySha256!==policy.policySha256||expected.adapterSha256!==policy.descriptor.adapterSha256||
      expected.evaluatorSha256!==policy.descriptor.evaluatorSha256||
      typeof source!=='string'||Buffer.byteLength(source)>4*1024*1024)
      fail('CANDIDATE_DISPATCH_BINDING_CHANGED');
    if(readPilotAttempt(root)||host.engine()!==engineId||host.list('label='+label)!=='')
      fail('PILOT_PRIOR_CLEANUP_REQUIRED');
    journal=reservePilotAttempt(root,identity);
    if(host.engine()!==engineId||host.list('label='+label)!==''||host.list('name=^/'+identity.name+'$')!=='')
      fail('PILOT_PRIOR_CLEANUP_REQUIRED');
    if(signal?.aborted)fail('CANDIDATE_DISPATCH_INTERRUPTED');
    journal.advance('Creating');
    id=host.query(policy.createArgs(attemptId),30000);
    if(!digest(id)){id=null;fail('PILOT_CONTAINER_ID_INVALID');}
    journal.advance('Created',id);
    policy.audit(attemptId,id,host.inspect(id));journal.advance('Audited');result.configurationAudited=true;
    if(host.engine()!==engineId)fail('PILOT_ENGINE_CHANGED');
    policy.audit(attemptId,id,host.inspect(id));
    if(signal?.aborted)fail('CANDIDATE_DISPATCH_INTERRUPTED');
    journal.advance('Starting');
    attachStarted=true;
    const child=await attach(id,source,signal);
    attachClosed=child?.closed===true;result.attachClosed=attachClosed;
    if(!attachClosed)fail('CANDIDATE_DISPATCH_ATTACH_UNCONFIRMED');
    if(child.interrupted||signal?.aborted)fail('CANDIDATE_DISPATCH_INTERRUPTED');
    if(host.engine()!==engineId)fail('PILOT_ENGINE_CHANGED');
    const actual=host.inspect(id);assertPilotContainerOwned(identity,id,actual);
    if(child.status!==0||actual.State?.Running!==false||actual.State?.Status!=='exited'||actual.State?.ExitCode!==0)
      fail('PILOT_GUEST_EXIT_UNCONFIRMED');
    journal.advance('Exited');
    observed=parseCandidateDispatchStream(child.stdout,expected);
  }catch(e){result.reason=reason(e);}
  finally{
    if(journal)try{
      if(attachStarted&&!attachClosed)fail('CANDIDATE_DISPATCH_ATTACH_UNCONFIRMED');
      if(journal.current.stage==='Reserved'){
        journal.advance('CleanupPending');journal.advance('Cleaned');journal.archive();
      }else{
        // Never guess the outcome of a create without an exact durable ID.
        if(!id||journal.current.containerId!==id)fail('PILOT_CREATE_OUTCOME_UNCERTAIN');
        if(host.engine()!==engineId)fail('PILOT_ENGINE_CHANGED');
        const found=host.list('name=^/'+identity.name+'$');
        if(found!==id)fail('PILOT_CONTAINER_OWNERSHIP_MISMATCH');
        assertPilotContainerOwned(identity,id,host.inspect(id));
        journal.advance('CleanupPending');
        if(host.engine()!==engineId)fail('PILOT_ENGINE_CHANGED');
        assertPilotContainerOwned(identity,id,host.inspect(id));
        if(host.query(['rm','-f',id],15000)!==id)fail('PILOT_CLEANUP_UNCONFIRMED');
        if(host.engine()!==engineId||host.list('name=^/'+identity.name+'$')!==''||
          host.list('id='+id)!==''||host.list('label='+label)!=='')
          fail('PILOT_CLEANUP_UNCONFIRMED');
        journal.advance('Cleaned');journal.archive();result.containerRemoved=true;
      }
    }catch(e){result.reason=reason(e);result.cleanupDebt=true;}
    try{
      if(readPilotAttempt(root)!==null||host.engine()!==engineId||host.list('label='+label)!=='')
        result.cleanupDebt=true;
    }catch{result.cleanupDebt=true;}
  }
  if(!result.reason&&!result.cleanupDebt&&result.configurationAudited&&result.attachClosed&&result.containerRemoved&&observed){
    try{
      const archive=readArchivedPilotAttempt(root,attemptId);
      if(!equal(archive.identity,identity)||!equal(archive.events.map(e=>e.stage),goodStages)||
        archive.recoveryClaimed||archive.events.at(-1).containerId!==id)
        fail('CANDIDATE_DISPATCH_ARCHIVE_CHANGED');
      result.archiveSha256=sha(JSON.stringify(archive));
      // Only now expose functional observations. Never a VERIFIED claim.
      result.observations=observed;result.status=observed.status;
    }catch(e){result.reason=reason(e);}
  }
  return result;
}
// END FROZEN LIFECYCLE COPY

async function main(args){
  if(args.length===0){console.log('V2_QUALIFICATION_DISPATCH NOT_RUN');return 0;}
  try{
    if(process.platform!=='win32'||args.length!==1||args[0]!=='--stdin'||
      process.env.DOCKER_HOST||process.env.DOCKER_CONTEXT||
      Object.keys(process.env).some(k=>/^NODE_|^OPENSSL_(CONF|MODULES)$/i.test(k)&&process.env[k]))
      fail('QUALIFICATION_OWNER_CONNECTION_INVALID');
    const envelope=await receiveOwnerEnvelope(readConnection());
    if(exact(envelope,['operation','challenge'])&&envelope.operation==='probe-qualification-owner'&&digest(envelope.challenge)){
      console.log(JSON.stringify({status:'QUALIFICATION_OWNER_HANDOFF_PROBED',challenge:envelope.challenge,executionEnabled:false}));
      return 0;
    }
    if(envelope?.operation==='probe-qualification-transport'){
      console.log(JSON.stringify(probeOwnerTransport(envelope)));
      return 0;
    }
    const observed=await dispatchOwnerEnvelope(envelope);
    console.log(JSON.stringify(observed));
    return 0;
  }catch(e){
    console.log(JSON.stringify({status:'BLOCKED',reason:reason(e),executionEnabled:false,runtimeQualified:false,generatedArtifactVerified:false}));
    return 2;
  }
}
if(process.argv[1]&&path.resolve(process.argv[1])===fileURLToPath(import.meta.url))process.exitCode=await main(process.argv.slice(2));
