// Read-only resource-absence observation. Not a cleanup receipt or dispatch.
import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {recoveryIdentity} from './native_exact_cleanup.mjs';
import {pilotHostTools,pilotLocalRoot} from './windows_pilot_lifecycle_qualification.mjs';
import {pinnedDispatchDocker} from './windows_pinned_dispatch_qualification.mjs';
import {readLocalImage} from './static_web_evaluation_host_bridge.mjs';
import {preparePilotPolicy} from './static_web_pilot_policy.mjs';
import {buildQualifiedCandidateBundle} from './static_web_build_qualification.mjs';

const fail=code=>{throw Error(code);};
export function inspectMissingJournal(value,{root,host,policy}){
  const expected=recoveryIdentity(value);
  if(policy.policySha256!==expected.policySha256||policy.imageId!==expected.imageId)
    fail('PILOT_MISSING_JOURNAL_POLICY_CHANGED');
  const check=()=>{
    if(!path.isAbsolute(root)||!fs.lstatSync(root).isDirectory()||
      fs.realpathSync(root).toLowerCase()!==path.resolve(root).toLowerCase())
      fail('PILOT_MISSING_JOURNAL_ROOT_INVALID');
    const names=fs.readdirSync(root).map(x=>x.toLowerCase());
    if(names.includes('active')||names.includes('attempt-'+expected.attemptId))
      fail('PILOT_MISSING_JOURNAL_PRESENT');
    if(host.engine()!==expected.engineId)fail('PILOT_ENGINE_CHANGED');
    if(host.list('name=^/'+expected.name+'$')!==''||
      host.list('label='+expected.label)!==''||
      host.list('label='+expected.label+'='+expected.attemptId)!==''||
      host.list('label=codingassistant.pilot-policy='+expected.policySha256)!=='')
      fail('PILOT_MISSING_JOURNAL_RESOURCE_PRESENT');
    if(host.engine()!==expected.engineId)fail('PILOT_ENGINE_CHANGED');
  };
  check();check();
  return {schemaVersion:1,status:'PILOT_MISSING_JOURNAL_RESOURCES_ABSENT',
    attemptId:expected.attemptId,engineId:expected.engineId,policySha256:expected.policySha256,
    imageId:expected.imageId,journalAbsent:true,resourcesAbsent:true,
    historicalExecutionKnown:false,executionEnabled:false,runtimeQualified:false};
}
function main(args){
  try{
    if(process.platform!=='win32'||args.length!==1||args[0]!=='--stdin'||
      Object.keys(process.env).some(k=>/^NODE_|^OPENSSL_(CONF|MODULES)$/i.test(k)&&process.env[k]))
      fail('PILOT_MISSING_JOURNAL_REQUEST_INVALID');
    const bytes=Buffer.alloc(4097);let size=0;
    while(size<bytes.length){const n=fs.readSync(0,bytes,size,bytes.length-size,null);if(!n)break;size+=n;}
    if(size>4096)fail('PILOT_MISSING_JOURNAL_REQUEST_INVALID');
    const request=JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes.subarray(0,size)));
    if(!request||Object.keys(request).length!==2||request.operation!=='inspect-missing-journal'||
      !Object.hasOwn(request,'identity'))fail('PILOT_MISSING_JOURNAL_REQUEST_INVALID');
    recoveryIdentity(request.identity);
    const env=process.env,docker=pinnedDispatchDocker(env),host=pilotHostTools(docker);
    const image=readLocalImage({env,docker}),bundle=buildQualifiedCandidateBundle();
    const policy=preparePilotPolicy(image,bundle.adapterSha256,bundle.evaluatorSha256);
    console.log(JSON.stringify(inspectMissingJournal(request.identity,{root:pilotLocalRoot(env),host,
      policy:{policySha256:policy.policySha256,imageId:policy.descriptor.imageId}})));
    return 0;
  }catch(e){
    console.log(JSON.stringify({status:'BLOCKED',reason:/^[A-Z_]{3,90}$/.test(e?.message??'')?e.message:'PILOT_MISSING_JOURNAL_BLOCKED',
      executionEnabled:false,runtimeQualified:false,generatedArtifactVerified:false}));
    return 2;
  }
}
if(process.argv[1]&&path.resolve(process.argv[1])===fileURLToPath(import.meta.url))process.exitCode=main(process.argv.slice(2));
