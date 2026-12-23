// The result of one run, written inside the container and checked again outside it.
// Reading a report proves nothing by itself: the outside also checks the container and its cleanup.
import {SECURITY_CASES} from './windows_aet8_trusted_guest.mjs';
import {FAILURES,SEEN_LIMIT,printable} from './simple_web_driver.mjs';

export const REPORT_LIMIT=64000;
export const BINDINGS=Object.freeze(['attemptId','candidateSha256','archiveSha256','evaluatorSha256','adapterSha256','policySha256','testListSha256']);
export const STEPS=Object.freeze(['files_match','files_unchanged','browser_protected','browser_closed','server_closed']);
const PROBLEMS=['FIRST_PAGE_MISSING','OUTSIDE_RESOURCE','FILE_MISSING','JSON_INVALID','BASE_TAG_NOT_SUPPORTED','JAVASCRIPT_INVALID'];
const exact=(x,keys)=>x!==null&&typeof x==='object'&&!Array.isArray(x)&&
  Object.keys(x).length===keys.length&&keys.every(k=>Object.hasOwn(x,k));
const states=(x,keys)=>exact(x,keys)&&keys.every(k=>x[k]===null||typeof x[k]==='boolean');
const plain=(x,max)=>typeof x==='string'&&x.length<=max&&/^[\x20-\x7e]*$/.test(x);
const fail=()=>{throw Error('SIMPLE_WEB_REPORT_INVALID');};

export const emptyReport=binding=>({schemaVersion:1,...binding,
  security:Object.fromEntries(SECURITY_CASES.map(k=>[k,null])),checks:Object.fromEntries(STEPS.map(k=>[k,null])),problems:null,results:[]});
function validResult(result,test){
  return exact(result,['id','passed','step','reason','seen'])&&result.id===test.id&&
    typeof result.seen==='string'&&result.seen.length<=SEEN_LIMIT&&printable(result.seen)===result.seen&&
    (result.passed===true?result.step===null&&result.reason===null&&result.seen==='':
      result.passed===false&&Number.isSafeInteger(result.step)&&result.step>=1&&result.step<=test.steps.length&&FAILURES.includes(result.reason));
}
export function parseSimpleWebReport(raw,binding,list){
  if(typeof raw!=='string'||raw.length>REPORT_LIMIT||!exact(binding,BINDINGS)||!/^[a-f0-9]{32}$/.test(binding.attemptId)||
    !BINDINGS.slice(1).every(k=>/^[a-f0-9]{64}$/.test(binding[k])))fail();
  let x;try{x=JSON.parse(raw);}catch{fail();}
  if(!exact(x,['schemaVersion',...BINDINGS,'security','checks','problems','results'])||x.schemaVersion!==1||
    !BINDINGS.every(k=>x[k]===binding[k])||!states(x.security,SECURITY_CASES)||!states(x.checks,STEPS)||
    !Array.isArray(x.results)||x.results.length>list.tests.length||!x.results.every((r,i)=>validResult(r,list.tests[i]))||
    x.problems!==null&&(!Array.isArray(x.problems)||x.problems.length>20||!x.problems.every(p=>
      exact(p,['code','file','reference'])&&PROBLEMS.includes(p.code)&&plain(p.file,140)&&plain(p.reference,140))))fail();
  const safe=SECURITY_CASES.every(k=>x.security[k]===true),c=x.checks;
  // Nothing may be claimed about the project before the container was shown to be safe and the files to be right.
  if(!safe&&(x.problems!==null||x.results.length||STEPS.some(k=>c[k]!==null)))fail();
  if(x.results.length&&(x.problems===null||x.problems.length||c.files_match!==true||c.browser_protected!==true))fail();
  const files=safe&&c.files_match===true&&c.files_unchanged===true&&x.problems!==null;
  const status=files&&x.problems.length?'BUILD_FAILED':
    !files||STEPS.some(k=>c[k]!==true)||x.results.length!==list.tests.length?'VERIFICATION_BLOCKED':
    x.results.every(r=>r.passed)?'CHECKS_PASSED_NOT_VERIFIED':'TESTS_FAILED';
  return Object.freeze({status,passed:x.results.filter(r=>r.passed).length,required:list.tests.length,
    problems:Object.freeze((x.problems??[]).map(Object.freeze)),results:Object.freeze(x.results.map(Object.freeze)),
    security:Object.freeze(x.security),checks:Object.freeze(c),
    executionEnabled:false,runtimeQualified:false,generatedArtifactVerified:false});
}
