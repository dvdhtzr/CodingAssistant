// Owner-local source-only preflight. Reuse the exact frozen build checker.
// Candidate bytes are never imported, evaluated, written as runnable files,
// served, or launched. vm.Script compiles syntax ONLY; no run method is used.
// This is not a sandbox, approval, provenance authority, or runtime receipt.
import fs from 'node:fs';
import vm from 'node:vm';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {createHash} from 'node:crypto';
import {inspectCandidateBuild} from './static_web_candidate_build.mjs';

const sha=value=>createHash('sha256').update(value).digest('hex');
const digest=value=>typeof value==='string'&&/^[a-f0-9]{64}$/.test(value)&&value.length===64;
const safe=value=>typeof value==='string'&&value.length<=140&&
  /^(?:[A-Za-z0-9_-]+\/){0,3}[A-Za-z0-9_-]+\.(?:html|css|js|json)$/.test(value)&&
  !/[\r\n]/.test(value)&&!value.split('/').some(part=>['node_modules','bin','obj','artifacts'].includes(part.toLowerCase()));
const fail=()=>{throw Error('SOURCE_PREFLIGHT_INPUT_INVALID');};

export function inspectSourcePackage(pkg,expectedSource){
  if(!pkg||!digest(expectedSource)||pkg.scope?.sourceFingerprint!==expectedSource||
    !Array.isArray(pkg.sourceFiles)||pkg.sourceFiles.length<1||pkg.sourceFiles.length>12)fail();
  const manifest=new Map(),seen=new Set();
  let total=0,characters=0;
  for(const file of pkg.sourceFiles){
    if(!file||!safe(file.path)||typeof file.content!=='string'||file.content.includes('\0')||
      file.content.length<1||file.content.length>16000||!digest(file.sha256)||
      sha(file.content)!==file.sha256||seen.has(file.path.toUpperCase()))fail();
    const bytes=Buffer.byteLength(file.content);
    total+=bytes;characters+=file.content.length;
    if(bytes>65536||total>160000||characters>120000)fail();
    seen.add(file.path.toUpperCase());manifest.set(file.path,file.content);
  }
  const order=(a,b)=>a.toUpperCase()<b.toUpperCase()?-1:a.toUpperCase()>b.toUpperCase()?1:0;
  const fingerprint=sha([...manifest.keys()].sort(order).map(name=>name+'\t'+sha(manifest.get(name))).join('\n'));
  if(fingerprint!==expectedSource)fail();
  const assets={resolve(method,target){
    const body=method==='GET'&&typeof target==='string'?manifest.get(target.slice(1)):undefined;
    return body===undefined?{status:404}:{status:200,body};
  }};
  const build=inspectCandidateBuild(assets,pkg.sourceFiles,content=>{
    try{new vm.Script(content);return true;}
    catch(error){if(error instanceof SyntaxError)return false;throw error;}
  });
  const hasJavaScriptAsset=[...manifest.keys()].some(name=>name.endsWith('.js'));
  // Additional source-plan checks, not a security boundary or proof of behavior.
  // Reject direct lexical uses of prohibited dynamic code tokens conservatively.
  const requiredAppAsset=manifest.has('app.js');
  const prohibitedDynamicCode=[...manifest].some(([name,content])=>name.endsWith('.js')&&/\b(?:eval|Function)\b/.test(content));
  const hints=[];
  if(!requiredAppAsset)hints.push('REQUIRED_APP_JS_MISSING');
  if(prohibitedDynamicCode)hints.push('PROHIBITED_DYNAMIC_CODE_TOKEN');
  if(!hasJavaScriptAsset)hints.push('NO_SEPARATE_JAVASCRIPT_ASSET');
  if(!build.local_assets_linked)hints.push('RESTRICTED_MARKUP_OR_ASSET_CONTRACT_REJECTED');
  if(!build.javascript_syntax)hints.push('CLASSIC_JAVASCRIPT_SYNTAX_REJECTED');
  return {classification:'SOURCE_ONLY_BUILD_PREFLIGHT',sourceSha256:fingerprint,
    files:manifest.size,hasJavaScriptAsset,rootEntryPresent:manifest.has('index.html'),
    javascriptSyntax:build.javascript_syntax,localAssetsLinked:build.local_assets_linked,
    requiredAppAsset,prohibitedDynamicCode,
    passed:build.javascript_syntax&&build.local_assets_linked&&requiredAppAsset&&!prohibitedDynamicCode,
    hints,generatedSourceExecuted:false,executionEnabled:false,runtimeQualified:false,productAccepted:false};
}

function main(args){
  try{
    if(args.length!==3||!path.isAbsolute(args[0])||!digest(args[1])||!digest(args[2])||
      Object.keys(process.env).some(k=>/^NODE_|^OPENSSL_(CONF|MODULES)$/i.test(k)&&process.env[k]))fail();
    const stat=fs.lstatSync(args[0]);
    if(!stat.isFile()||stat.isSymbolicLink()||stat.size<1||stat.size>2*1024*1024)fail();
    const bytes=fs.readFileSync(args[0]);
    if(bytes.length!==stat.size||sha(bytes)!==args[1])fail();
    const pkg=JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes));
    const result=inspectSourcePackage(pkg,args[2]);
    console.log(JSON.stringify({...result,reviewFileSha256:args[1]}));
    return result.passed?0:2;
  }catch{
    console.log(JSON.stringify({classification:'SOURCE_ONLY_BUILD_PREFLIGHT',passed:false,
      reason:'SOURCE_PREFLIGHT_INPUT_INVALID',generatedSourceExecuted:false,executionEnabled:false,runtimeQualified:false,productAccepted:false}));
    return 2;
  }
}
if(process.argv[1]&&path.resolve(process.argv[1])===fileURLToPath(import.meta.url))process.exitCode=main(process.argv.slice(2));
