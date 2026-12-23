#!/usr/bin/env node
// CodingAssistant starts this to test one version of a simple web project in Docker.
// The request is the first line of standard input. A line "cancel", or the end of the input, stops the run and
// removes its container. Each line of output is a stage or, at the end, the result.
// Only the versions in simple_web_allowed_versions.json can run. The request cannot change that.
import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {pinnedDispatchDocker} from './windows_pinned_dispatch_qualification.mjs';
import {pilotHostTools,pilotLocalRoot} from './windows_pilot_lifecycle_qualification.mjs';
import {readLocalImage} from './static_web_evaluation_host_bridge.mjs';
import {bindSimpleWebFiles,simpleWebBundle,simpleWebTransport} from './simple_web_bundle.mjs';
import {prepareSimpleWebPolicy} from './simple_web_policy.mjs';
import {attachContainer,runInContainer,reasonOf} from './simple_web_container.mjs';
import {digest,engineVersion,imageDigest,toolsSha256} from './simple_web_receipt.mjs';

const REQUEST_LIMIT=1_000_000;
const fail=code=>{throw Error(code);};
const exact=(x,keys)=>x!==null&&typeof x==='object'&&!Array.isArray(x)&&
  Object.keys(x).length===keys.length&&keys.every(k=>Object.hasOwn(x,k));
const versions=x=>x!==null&&typeof x==='object'&&!Array.isArray(x)&&
  Object.entries(x).every(([name,hash])=>/^[a-z0-9][a-z0-9-]{0,59}$/.test(name)&&digest(hash));

export function allowedVersions(text=fs.readFileSync(new URL('./simple_web_allowed_versions.json',import.meta.url),'utf8')){
  const list=JSON.parse(text);
  if(!exact(list,['schemaVersion','samples','generated'])||list.schemaVersion!==1||!versions(list.samples)||!versions(list.generated))
    fail('SIMPLE_WEB_ALLOWED_VERSIONS_INVALID');
  return new Set([...Object.values(list.samples),...Object.values(list.generated)]);
}
export function parseRequest(line){
  let x;try{x=JSON.parse(line);}catch{fail('SIMPLE_WEB_REQUEST_INVALID');}
  if(!exact(x,['schemaVersion','attemptId','origin','sourceSha256','files','testList','receipt'])||x.schemaVersion!==1||
    !/^[a-f0-9]{32}$/.test(x.attemptId)||!/^engineering-run:[a-f0-9]{32}$/.test(x.origin)||!digest(x.sourceSha256)||
    !Array.isArray(x.files)||x.files.length<1||x.files.length>12||
    !x.files.every(f=>exact(f,['path','content'])&&typeof f.path==='string'&&typeof f.content==='string')||
    !exact(x.receipt,['engineVersion','toolsSha256','imageDigest']))fail('SIMPLE_WEB_REQUEST_INVALID');
  return x;
}
export async function runProject(request,{env=process.env,docker,attach,root,allowed=allowedVersions(),signal,onStage=()=>{}}={}){
  // Before Docker is even asked anything: is this one of the versions that may run?
  const fingerprint=bindSimpleWebFiles(request.files,request.origin).files.sourceFingerprint;
  if(fingerprint!==request.sourceSha256)fail('SIMPLE_WEB_SOURCE_CHANGED');
  if(!allowed.has(fingerprint))fail('SIMPLE_WEB_VERSION_NOT_ALLOWED');
  if(toolsSha256()!==request.receipt.toolsSha256)fail('SIMPLE_WEB_CHECKS_CHANGED');
  docker??=pinnedDispatchDocker(env);root??=pilotLocalRoot(env);
  attach??=(id,source,token)=>attachContainer(env.CA_PILOT_DOCKER_EXE,id,source,env,token,onStage);
  const engineId=pilotHostTools(docker).engine(),image=readLocalImage({env,docker});
  if(engineVersion(docker)!==request.receipt.engineVersion)fail('SIMPLE_WEB_ENGINE_CHANGED');
  if(imageDigest(image)!==request.receipt.imageDigest)fail('SIMPLE_WEB_IMAGE_CHANGED');
  const bundle=simpleWebBundle(),policy=prepareSimpleWebPolicy(image,bundle.adapterSha256,bundle.evaluatorSha256);
  const transport=simpleWebTransport({bundle,files:request.files,origin:request.origin,testList:request.testList,
    policySha256:policy.policySha256,attemptId:request.attemptId});
  return runInContainer({transport,policy,root,engineId,docker,attach,signal});
}
export async function main({input=process.stdin,output=process.stdout,run=runProject}={}){
  const stop=new AbortController();
  const write=message=>output.write(JSON.stringify(message)+'\n');
  let first,text='';
  const line=new Promise(resolve=>{first=resolve;});
  input.setEncoding('utf8');
  input.on('data',chunk=>{
    text+=chunk;
    for(let end;(end=text.indexOf('\n'))>=0;text=text.slice(end+1)){
      if(first){first(text.slice(0,end));first=null;}else if(text.slice(0,end)==='cancel')stop.abort();
    }
    if(text.length>REQUEST_LIMIT){first?.('');first=null;stop.abort();}
  });
  const ended=()=>{first?.('');first=null;stop.abort();};
  input.once('end',ended);input.once('error',ended);
  let attemptId=null,result;
  try{
    const request=parseRequest(await line);attemptId=request.attemptId;
    result=await run(request,{signal:stop.signal,onStage:stage=>write({stage})});
  }catch(e){
    const reason=reasonOf(e);
    result={status:'VERIFICATION_BLOCKED',containerId:null,containerRemoved:false,cleanupDebt:false,reason,report:null};
  }
  write({result:{status:result.status,attemptId,containerId:result.containerId,containerRemoved:result.containerRemoved,
    cleanupDebt:result.cleanupDebt,reason:result.reason,
    report:result.report&&{problems:result.report.problems,results:result.report.results}}});
  input.destroy?.();
}
if(process.argv[1]&&path.resolve(process.argv[1])===fileURLToPath(import.meta.url)){
  if(process.argv.length>2){console.error('This is started by CodingAssistant and takes no arguments.');process.exitCode=2;}
  else await main();
}
