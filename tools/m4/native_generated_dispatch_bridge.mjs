// Owner-host bridge for the #76 generated candidate dispatch. It reconstructs
// the exact reviewed candidate from owner-local admission, archive and the
// complete fourteen-attempt evidence (identical inputs to the read-only
// transport preview) and hands them to dispatchReviewedCandidate. That call
// reconstructs the reserved transport and then FAILS CLOSED at
// requireGeneratedExecutionGrant: no generated source is executed, no
// container is created, and no caller-supplied program, flag, boolean or
// environment variable can open the gate. There is no success path here until
// the owner separately lifts the closed executable policy on a qualified
// Windows host.
import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {readLocalReceipt,readLocalImage} from './static_web_evaluation_host_bridge.mjs';
import {pilotHostTools,pilotLocalRoot} from './windows_pilot_lifecycle_qualification.mjs';
import {pinnedDispatchDocker} from './windows_pinned_dispatch_qualification.mjs';
import {readPilotAttempt} from './static_web_pilot_attempt_journal.mjs';
import {readDispatchPins} from './static_web_pilot_evidence.mjs';
import {dispatchReviewedCandidate} from './static_web_candidate_dispatch.mjs';
const fail=code=>{throw Error(code);};
const exact=(x,keys)=>x!==null&&typeof x==='object'&&!Array.isArray(x)&&
  Object.keys(x).length===keys.length&&keys.every(k=>Object.hasOwn(x,k));
const receipt=/^windows-static-web-[0-9a-f]{12}\.json$/;
const label='codingassistant.static-web-pilot-qualification';
const fields=['operation','trustedReceiptName','receiptNames','currentScope','criteria',
  'reviewedContract','archiveBase64','selection','reservedDescriptor'];
// The dispatch request carries exactly the reviewed reconstruction inputs plus
// the reserved transport descriptor the single-use admission was staged with.
// Generated dispatch requires the complete seven-receipt evidence (including
// dispatch and pinned interruptions); fewer receipts cannot even reconstruct.
export async function dispatchLocalCandidate(request,{platform=process.platform,env=process.env,docker,
  readReceipt=readLocalReceipt,readPins=readDispatchPins,dispatch=dispatchReviewedCandidate,signal}={}){
  if(platform!=='win32'||env.DOCKER_HOST||env.DOCKER_CONTEXT)fail('PILOT_LOCAL_WINDOWS_ONLY');
  if(!exact(request,fields)||request.operation!=='dispatch-reviewed-candidate'||
    typeof request.trustedReceiptName!=='string'||!receipt.test(request.trustedReceiptName)||
    !Array.isArray(request.receiptNames)||request.receiptNames.length!==7||
    new Set([request.trustedReceiptName,...request.receiptNames]).size!==8||
    !request.receiptNames.every(x=>typeof x==='string'&&receipt.test(x))||
    typeof request.archiveBase64!=='string'||request.archiveBase64.length>2800000||
    !/^[A-Za-z0-9+/]+={0,2}$/.test(request.archiveBase64)||
    request.reservedDescriptor===null||typeof request.reservedDescriptor!=='object'||Array.isArray(request.reservedDescriptor))
    fail('GENERATED_DISPATCH_REQUEST_INVALID');
  const archive=Buffer.from(request.archiveBase64,'base64');
  if(archive.length>2*1024*1024||archive.toString('base64')!==request.archiveBase64)
    fail('GENERATED_DISPATCH_REQUEST_INVALID');
  const root=pilotLocalRoot(env),host=pilotHostTools(docker);
  if(readPilotAttempt(root)!==null||host.list('label='+label)!=='')fail('PILOT_PRIOR_CLEANUP_REQUIRED');
  const engineId=host.engine(),imageMetadata=readLocalImage({platform,env,docker});
  const [working,negatives,interruptions,boundary,build,dispatchReceipt,pinnedInterruptions]=
    request.receiptNames.map(name=>readReceipt(name,env));
  const inputs={currentScope:request.currentScope,selection:request.currentScope,archive,criteria:request.criteria,
    reviewedContract:request.reviewedContract,qualificationReport:readReceipt(request.trustedReceiptName,env),
    currentImageMetadata:imageMetadata};
  const pilotInputs={working,negatives,interruptions,boundary,build,dispatch:dispatchReceipt,
    pinnedInterruptions,imageMetadata,engineId,root};
  // Fails closed inside dispatchReviewedCandidate at requireGeneratedExecutionGrant.
  return dispatch(inputs,pilotInputs,request.selection,readPins(env),request.reservedDescriptor,signal);
}
export async function main(args=process.argv.slice(2)){
  if(args.length===0){console.log('GENERATED_DISPATCH NOT_RUN');return 0;}
  try{
    if(args.length!==1||args[0]!=='--stdin')fail('GENERATED_DISPATCH_REQUEST_INVALID');
    if(Object.keys(process.env).some(k=>/^NODE_|^OPENSSL_(CONF|MODULES)$/i.test(k)&&process.env[k]))
      fail('PILOT_DISPATCH_ENVIRONMENT_OVERRIDE');
    const buffer=Buffer.alloc(3*1024*1024+1);let size=0;
    while(size<buffer.length){const n=fs.readSync(0,buffer,size,buffer.length-size,null);if(!n)break;size+=n;}
    if(size>=buffer.length)fail('GENERATED_DISPATCH_REQUEST_INVALID');
    const request=JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(buffer.subarray(0,size)));
    const result=await dispatchLocalCandidate(request,{docker:pinnedDispatchDocker(process.env)});
    // Reached only if the owner has lifted the closed grant. The result is a
    // candidate-dispatch-lifecycle receipt, never an auto-VERIFIED claim.
    console.log(JSON.stringify(result));
    return result&&result.status&&result.status!=='VERIFICATION_BLOCKED'?0:2;
  }catch(e){
    console.log(JSON.stringify({status:'BLOCKED',
      reason:/^[A-Z_]{3,90}$/.test(e?.message??'')?e.message:'GENERATED_DISPATCH_BLOCKED',
      generatedSourceExecuted:false,executionEnabled:false,runtimeQualified:false,generatedArtifactVerified:false}));
    return 2;
  }
}
if(process.argv[1]&&path.resolve(process.argv[1])===fileURLToPath(import.meta.url))process.exitCode=await main();
