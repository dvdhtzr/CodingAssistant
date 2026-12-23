#!/usr/bin/env node
// Remembers that the Docker safety checks passed, and with exactly which programs, image and check files.
// CodingAssistant refuses to test a project while this record is missing or does not match what is installed now.
// It gives no permission to run anything: simple_web_allowed_versions.json decides that.
import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {createHash} from 'node:crypto';
import {pinnedDispatchDocker} from './windows_pinned_dispatch_qualification.mjs';
import {validatePinnedImage} from './windows_docker_qualification.mjs';
import {readLocalImage} from './static_web_evaluation_host_bridge.mjs';

const fail=code=>{throw Error(code);};
const sha=x=>createHash('sha256').update(x).digest('hex');
export const digest=x=>typeof x==='string'&&/^[a-f0-9]{64}$/.test(x);

// Every script in this folder, with Windows line endings ignored. CodingAssistant calculates the same value.
export function toolsSha256(folder=fileURLToPath(new URL('./',import.meta.url))){
  const names=fs.readdirSync(folder).filter(n=>n.endsWith('.mjs')).sort();
  return sha(names.map(n=>n+'\t'+sha(fs.readFileSync(path.join(folder,n),'utf8').replace(/\r\n/g,'\n'))).join('\n'));
}
export function engineVersion(docker){
  const reply=docker(['version','--format','{{.Server.Version}}'],10000),version=reply?.stdout?.trim();
  if(reply?.status!==0||!/^[0-9A-Za-z.+-]{1,40}$/.test(version??''))fail('SIMPLE_WEB_ENGINE_UNAVAILABLE');
  return version;
}
export const imageDigest=image=>validatePinnedImage(image).registryDigest;
export function receiptPath(env){
  if(!env.LOCALAPPDATA||!path.isAbsolute(env.LOCALAPPDATA))fail('SIMPLE_WEB_RECEIPT_PATH_INVALID');
  return path.join(env.LOCALAPPDATA,'CodingAssistant','docker-safety.json');
}
export function clearReceipt(env=process.env){fs.rmSync(receiptPath(env),{force:true});}
export function writeReceipt(commit,{env=process.env,docker,image,now=new Date()}={}){
  if(!/^[a-f0-9]{40}$/.test(commit??''))fail('SIMPLE_WEB_RECEIPT_COMMIT_REQUIRED');
  docker??=pinnedDispatchDocker(env);image??=readLocalImage({env,docker});
  const receipt={schemaVersion:1,status:'PASSED',commit,recordedAtUtc:now.toISOString(),
    nodeExe:fs.realpathSync(process.execPath),nodeSha256:env.CA_PILOT_NODE_SHA256,
    dockerExe:fs.realpathSync(env.CA_PILOT_DOCKER_EXE),dockerSha256:env.CA_PILOT_DOCKER_SHA256,
    engineVersion:engineVersion(docker),imageDigest:imageDigest(image),toolsSha256:toolsSha256()};
  const file=receiptPath(env),partial=file+'.new';
  fs.mkdirSync(path.dirname(file),{recursive:true});
  fs.writeFileSync(partial,JSON.stringify(receipt,null,2)+'\n');
  fs.renameSync(partial,file);
  return receipt;
}
export function main(argv=process.argv.slice(2)){
  try{
    if(argv.length===1&&argv[0]==='--clear')clearReceipt();
    else if(argv.length===2&&argv[0]==='--write')writeReceipt(argv[1]);
    else{console.error('Used by scripts/windows/Test-DockerSafety.ps1: --clear, or --write <commit>');return 2;}
    return 0;
  }catch(e){console.error(/^[A-Z_]{3,90}$/.test(e?.message??'')?e.message:'SIMPLE_WEB_RECEIPT_FAILED');return 2;}
}
if(process.argv[1]&&path.resolve(process.argv[1])===fileURLToPath(import.meta.url))process.exitCode=main();
