// Builds the one program that is sent into the container, from an exact list of checked-in files.
// Nothing from a project becomes part of that program: project files travel as encoded data.
import fs from 'node:fs';
import {createHash} from 'node:crypto';
import {createCandidateAssets} from './static_web_candidate_assets.mjs';
import {checkTestList,testListSha256} from './simple_web_test_list.mjs';

const sha=x=>createHash('sha256').update(x).digest('hex');
const fail=code=>{throw Error(code);};
const MARKER='__CA_SIMPLE_WEB_INPUT__',ENTRY='simple_web_guest.mjs';
export const GUEST_MODULES=Object.freeze(['windows_aet8_trusted_guest.mjs','windows_chromium_sandbox_guest.mjs',
  'windows_aet8_pipe_driver.mjs','static_web_candidate_assets.mjs',
  'static_web_candidate_server.mjs','static_web_candidate_driver.mjs','simple_web_test_list.mjs','simple_web_page_check.mjs',
  'simple_web_driver.mjs','simple_web_test_runner.mjs','simple_web_report.mjs','simple_web_run.mjs',ENTRY]);
// The files that decide whether a test passes.
const EVALUATOR=['simple_web_test_list.mjs','simple_web_page_check.mjs','simple_web_driver.mjs','simple_web_test_runner.mjs','simple_web_report.mjs'];
function once(text,from,to){
  if(text.split(from).length!==2)fail('SIMPLE_WEB_BUNDLE_CHANGED');
  return text.replace(from,()=>to);
}
function read(name){
  const file=new URL('./'+name,import.meta.url),stat=fs.lstatSync(file);
  if(!stat.isFile()||stat.isSymbolicLink()||stat.size>100000)fail('SIMPLE_WEB_BUNDLE_CHANGED');
  return fs.readFileSync(file,'utf8').replace(/\r\n/g,'\n');
}
export function simpleWebBundle(){
  const sources=Object.fromEntries(GUEST_MODULES.map(name=>[name,read(name)])),used=new Set(),done=new Map();
  const build=(name,parents=[])=>{
    if(!Object.hasOwn(sources,name)||parents.includes(name))fail('SIMPLE_WEB_BUNDLE_CHANGED');
    used.add(name);
    if(done.has(name))return done.get(name);
    let code=sources[name];
    if(name==='windows_aet8_trusted_guest.mjs')
      code=once(code,'async function security(){','export async function security(){');
    code=code.replace(/from '\.\/([a-z0-9_]+\.mjs)'/g,(_,next)=>
      "from 'data:text/javascript;base64,"+Buffer.from(build(next,[...parents,name])).toString('base64')+"'");
    if(/from\s*['"]\.\.?\//.test(code))fail('SIMPLE_WEB_BUNDLE_CHANGED');
    done.set(name,code);return code;
  };
  const source=build(ENTRY);
  if(used.size!==GUEST_MODULES.length||source.split(MARKER).length!==2)fail('SIMPLE_WEB_BUNDLE_CHANGED');
  return Object.freeze({source,adapterSha256:sha(source),
    evaluatorSha256:sha(EVALUATOR.map(name=>name+'\t'+sha(sources[name])).join('\n'))});
}
// Ties the exact bytes of every file together. "origin" says where the files came from.
export function bindSimpleWebFiles(input,origin){
  const files=[...input].sort((a,b)=>a.path<b.path?-1:a.path>b.path?1:0)
    .map(({path,content})=>({path,sha256:sha(content),utf8Bytes:Buffer.byteLength(content),content}));
  const manifest=files.map(({content,...entry})=>entry);
  const upper=f=>f.path.toUpperCase();
  const sourceFingerprint=sha([...manifest].sort((a,b)=>upper(a)<upper(b)?-1:upper(a)>upper(b)?1:0).map(f=>f.path+'\t'+f.sha256).join('\n'));
  const archiveSha256=sha(JSON.stringify({origin,files}));
  const candidateSha256=sha(JSON.stringify({origin,archiveSha256,sourceFingerprint}));
  const binding={admissionSha256:sha('simple-web:'+candidateSha256),candidateSha256,archiveSha256,sourceFingerprint,files:manifest};
  const payloadJson=JSON.stringify({schemaVersion:1,...binding,files});
  createCandidateAssets(payloadJson,binding);
  return {payloadJson,files:binding};
}
export function simpleWebTransport({bundle,files,origin,testList,policySha256,attemptId}){
  const list=checkTestList(testList),bound=bindSimpleWebFiles(files,origin);
  const binding=Object.freeze({attemptId,candidateSha256:bound.files.candidateSha256,archiveSha256:bound.files.archiveSha256,
    evaluatorSha256:bundle.evaluatorSha256,adapterSha256:bundle.adapterSha256,policySha256,testListSha256:testListSha256(list)});
  const source=once(bundle.source,MARKER,Buffer.from(JSON.stringify({...bound,testList:list,binding})).toString('base64'));
  if(Buffer.byteLength(source)>4*1024*1024)fail('SIMPLE_WEB_BUNDLE_TOO_LARGE');
  return Object.freeze({source,binding,list});
}
