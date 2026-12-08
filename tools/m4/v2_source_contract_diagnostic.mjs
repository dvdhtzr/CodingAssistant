// Opt-in Calculation Journal source diagnostic. The frozen build checker is unchanged.
// No candidate evaluation, import, browser, model, or runtime authority.
import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {createHash} from 'node:crypto';
import {inspectSourcePackage} from './v2_candidate_source_preflight.mjs';

export const version='calculation-journal-source-diagnostic-v1';
export const criteria=Object.freeze({
  'arithmetic:1':'Starting at 0, mouse buttons 2, Add, 3 and Equals display 5.',
  'arithmetic:2':'Starting at 0, keyboard input 12.5/2 followed by Enter displays 6.25.',
  'arithmetic:3':'Keyboard input 0.1+0.2 followed by Enter displays 0.3.',
  'arithmetic:4':'Typing 19 then Backspace displays 1; typing 2 displays 12. After Clear, 9/0 displays Cannot divide by zero; Clear displays 0 and 6/2 displays 3.',
  'history:1':'After 8+2, Clear and Back recall display 10; after Clear and 7*3, History contains two entries and recalling 8 + 2 = 10 displays 10.',
  'history:2':'After 2+3 displays 5, reload the page; History contains one entry and recalling 2 + 3 = 5 displays 5.',
  'history:3':'After 2+3 displays 5, restart the browser with the same private profile; History contains one entry and recalling 2 + 3 = 5 displays 5.'
});
const all=Object.keys(criteria),history=all.slice(4);
export const sha=value=>createHash('sha256').update(value).digest('hex');
const digest=value=>typeof value==='string'&&/^[a-f0-9]{64}$/.test(value);
const invalid=()=>{throw Error('SOURCE_DIAGNOSTIC_INPUT_INVALID');};
const flags=()=>({generatedSourceExecuted:false,executionEnabled:false,runtimeQualified:false,productAccepted:false,coverageApproved:false});
const has=(o,k)=>Object.hasOwn(o,k);

// Parse only after the exact frozen restricted-markup preflight has succeeded.
// This secondary scanner records literal native elements, not browser accessibility trees.
// Comments and raw-text elements never supply fake controls. Unsupported or ambiguous
// label text is treated as unknown, not as an absent accessible name.
function elements(html){
  const rows=[],stack=[];
  const tokens=/<!--[\s\S]*?-->|<!doctype html\s*>|<(script|style|title)\b[^>]*>[\s\S]*?<\/\1\s*>|<\/([a-z][a-z0-9]*)\s*>|<([a-z][a-z0-9]*)(?=[\s>])([^<>]*)>|[^<]+/gi;
  let at=0;
  for(const token of html.matchAll(tokens)){
    if(token.index!==at)invalid();
    at+=token[0].length;
    if(token[0].startsWith('<!--')||/^<!doctype/i.test(token[0])||token[1])continue;
    if(token[2]){
      if(stack.pop()?.tag!==token[2].toLowerCase())invalid();
    }else if(token[3]){
      const tag=token[3].toLowerCase(),attrs=Object.create(null);
      for(const attr of token[4].matchAll(/([a-z][a-z0-9_-]*)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'))?/gi))
        attrs[attr[1].toLowerCase()]=attr[2]??attr[3]??null;
      const row={tag,attrs,text:'',nested:false};
      rows.push(row);
      if(stack.length)stack.at(-1).nested=true;
      if(!['meta','link','br','hr'].includes(tag))stack.push(row);
    }else{
      for(const row of stack)row.text+=token[0];
    }
  }
  if(at!==html.length||stack.length)invalid();
  return rows;
}
function literalName(row){
  if(has(row.attrs,'aria-labelledby')||has(row.attrs,'aria-hidden')||has(row.attrs,'hidden')||has(row.attrs,'disabled'))return null;
  const name=row.attrs['aria-label']??(row.nested?null:row.text.trim().replace(/\s+/g,' '));
  return typeof name==='string'&&!name.includes('&')?name:null;
}
export function diagnoseSourcePackage(pkg,expectedSource){
  const build=inspectSourcePackage(pkg,expectedSource);
  const findings=[];
  const add=(code,criterionIds,file,severity,detail)=>findings.push({code,criterionIds,file,severity,detail});
  if(!build.passed){
    add('BUILD_PREFLIGHT_REJECTED',all,'index.html','violation','Resolve the unchanged source-build preflight hints first.');
  }else{
    const html=pkg.sourceFiles.find(f=>f.path==='index.html').content;
    const js=pkg.sourceFiles.find(f=>f.path==='app.js').content;
    const rows=elements(html);
    const output=rows.filter(r=>r.tag==='output'&&r.attrs.id==='display');
    if(output.length!==1)
      add('NATIVE_DISPLAY_OUTPUT_REQUIRED',all,'index.html','violation','The specification requires a native output with id display in index.html.');
    else if(!output[0].nested&&!output[0].text.includes('&')&&output[0].text.trim()!=='0')
      add('DISPLAY_INITIAL_ZERO_REQUIRED',['arithmetic:1','arithmetic:2'],'index.html','violation','The literal native output must initially display 0.');
    const sections=rows.filter(r=>r.tag==='section'&&r.attrs['aria-label']==='Calculation history');
    if(sections.length!==1)
      add('NATIVE_HISTORY_SECTION_REQUIRED',history,'index.html','violation','The specification requires one native section labelled Calculation history.');
    const buttons=rows.filter(r=>r.tag==='button');
    const required=[['2',['arithmetic:1']],['3',['arithmetic:1']],['Add',['arithmetic:1']],
      ['Equals',['arithmetic:1']],['Clear',['arithmetic:4','history:1']],['Back recall',['history:1']],['History',history]];
    for(const [label,ids] of required){
      if(!buttons.some(r=>literalName(r)===label)){
        const uncertain=buttons.some(r=>literalName(r)===null);
        add('REQUIRED_BUTTON_NAME_'+label.toUpperCase().replace(' ','_'),ids,'index.html',
          uncertain?'review':'violation','The specification requires a native button with exact accessible name '+label+'.');
      }
    }
    // Narrow source signatures from the retained staged child: these are review hints
    // only. Text matching cannot prove reachability or absence of alternate handlers.
    const literalIdRoute=/\.id\.replace\(\s*['"]button['"]\s*,\s*['"]['"]\s*\)/.test(js)&&
      /handleInput\(\s*action\s*\)/.test(js);
    const symbolicBranches=/\[\s*['"]\+['"]\s*,\s*['"]-['"]\s*,\s*['"]\*['"]\s*,\s*['"]\/['"]\s*\]\.includes\(\s*value\s*\)/.test(js)&&
      /value\s*===\s*['"]=['"]/.test(js);
    if(literalIdRoute&&symbolicBranches&&buttons.some(r=>r.attrs.id==='buttonAdd')&&buttons.some(r=>r.attrs.id==='buttonEquals'))
      add('LITERAL_BUTTON_ACTION_ROUTE_REVIEW',['arithmetic:1'],'app.js','review','Observed ID-derived Add/Equals routing alongside symbolic +/= branches. Inspect normalization before inference or execution.');
    if(/value\s*===\s*['"]Clear['"]\s*\)\s*\{[^{}]{0,1000}\blastCalculation\s*=\s*null\s*;/.test(js))
      add('CLEAR_RECALL_STATE_REVIEW',['history:1'],'app.js','review','Observed a Clear branch assigning null to lastCalculation. Check retention of the last successful result.');
    if(/event\.key\b/.test(js)&&/key\s*===\s*['"]Backspace['"]\s*\)\s*\{\s*handleInput\(\s*['"]Back['"]\s*\)/.test(js))
      add('BACKSPACE_RECALL_ROUTE_REVIEW',['arithmetic:4'],'app.js','review','Observed Backspace routed to Back; check that it removes one input digit rather than recalling a result.');
  }
  const criterionDiagnostics=all.map(id=>({id,text:criteria[id],
    findings:findings.filter(f=>f.criterionIds.includes(id)).map(f=>f.code),
    verification:'NOT_VERIFIED'}));
  return {version,classification:'SOURCE_ONLY_CONTRACT_DIAGNOSTIC',sourceSha256:build.sourceSha256,
    buildPreflight:build,findings,criterionDiagnostics,
    disposition:findings.some(f=>f.severity==='violation')?'SOURCE_CONTRACT_VIOLATIONS':
      findings.length?'SOURCE_REVIEW_REQUIRED':'NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS',
    ...flags()};
}

// The cohort draft binds the successful historical repair as evidence only. It
// grants no new generation, repair, mapping or execution authority.
export function prepareCohort(report,reportSha256,implementationCommit){
  const prior='8fd550fd21c5585a622a64aa999c10fb39059d2c';
  const expectedChild='9c7222c2787788bf929166543b903abf';
  const expectedSource='3f102474255230e249c5671733da901cc3f2d227f00185852e3b30cf35b154cf';
  const expectedLineage='216c7886c9fd287e88641cce10f8b548d38ddc00f242ea8eece1016ce1f86a16';
  const expectedConsent='2f80d580b7cabd2818ed01a2172b6b1cd607e0b0046698e84eeaa2231894ca7e';
  if(!digest(reportSha256)||!(/^[a-f0-9]{40}$/.test(implementationCommit))||
    report?.commit!==prior||report.phase!=='Repair'||report.stage!=='CompleteStagedSourceOnlyRepair'||
    report.passed!==true||report.repairAuthorized!==true||report.repairAdmitted!==true||
    report.repairRecheckAdmitted!==true||report.independentRecheckPassed!==true||
    report.historicalSourceReadbackPassed!==true||report.sourceBuildPreflightPassed!==true||
    report.repairJobState!=='Succeeded'||report.recheckJobState!=='Succeeded'||
    report.previewSha256!==expectedConsent||report.confirmation!=='AUTHORIZE RETAINED STAGED SUCCESSOR '+expectedConsent||
    report.childRunId!==expectedChild||report.repairCycleId!=='ce14c73ae56cf87baff91ee1acebe718'||
    report.recheckId!=='8f606a6b41df2efab14485a71a5c0b43'||
    ['generatedSourceExecuted','executionEnabled','runtimeQualified','productAccepted'].some(k=>report[k]!==false))invalid();
  const child=report.childEvidence;
  if(child?.childRunId!==expectedChild||child.scope?.engineeringRunId!==expectedChild||
    child.scope.sourceFingerprint!==expectedSource||child.scope.lineageSha256!==expectedLineage||
    child.scope.executionEnabled!==false||child.scope.verificationStatus!=='GENERATED_NOT_TESTED'||
    child.binding?.successor?.failedChildRunId!=='6489091988e8f65ab76ff65e46ca1dac'||
    child.binding.parentRunId!=='b173d806c2b32ffe2694a87738452bfd'||
    child.binding.successor.failedCycleId!=='365bf03d81e4036bbfa6239f7bf8ed36'||
    !Array.isArray(child.parentReceipts)||child.parentReceipts.length!==2||
    !Array.isArray(child.stageReceipts)||child.stageReceipts.length!==2)invalid();
  const receipts=[...child.parentReceipts,...child.stageReceipts];
  if(new Set(receipts.map(r=>r.leaseId)).size!==4||
    receipts.some((r,i)=>r.sequence!==13+i||!digest(r.beforeSourceSha256)||!digest(r.afterSourceSha256)||
      !digest(r.responseSha256)||!digest(r.changesSha256)||i>0&&r.beforeSourceSha256!==receipts[i-1].afterSourceSha256)||
    receipts[1].afterSourceSha256!==child.binding.parentSourceSha256||receipts[3].afterSourceSha256!==expectedSource)invalid();
  if(child.binding.model!=='qwen2.5-coder:14b'||child.binding.modelDigest!=='9ec8897f747e246e970bc5cfdda85d22f1123dc2e3d34978a010a75968716849'||
    report.preview?.reviewer!=='qwen3.5:9b'||report.preview.reviewerDigest!=='56671c2ab9385f9cfcb404638e32cd62d88e3501d44822208363c010179a3c90'||
    report.preview.qa!=='qwen3.6:35b-a3b'||report.preview.qaDigest!=='a7eb95c53bcf96b4bdd008d0fab4a5dac88047d9c1a7a9ab88ed453423fbd87c'||
    report.preview.serverVersion!=='0.40.18')invalid();
  const diagnostic=diagnoseSourcePackage(child,expectedSource);
  if(diagnostic.disposition!=='SOURCE_CONTRACT_VIOLATIONS')invalid();
  const plan={version:'v8-new-bounded-source-cohort-draft-v1',implementationCommit,diagnosticVersion:version,
    historicalEvidence:{reportSha256,priorCommit:prior,childRunId:expectedChild,sourceSha256:expectedSource,
      lineageSha256:expectedLineage,consumedSuccessorPreviewSha256:expectedConsent,
      disposition:diagnostic.disposition,diagnosticSha256:sha(JSON.stringify(diagnostic))},
    criteria:all.map(id=>({id,text:criteria[id]})),
    proposedModelPins:{coder:child.binding.model,coderDigest:child.binding.modelDigest,
      reviewer:report.preview.reviewer,reviewerDigest:report.preview.reviewerDigest,
      qa:report.preview.qa,qaDigest:report.preview.qaDigest,serverVersion:report.preview.serverVersion},
    scenarios:[{id:'positive',maximumInitialGenerations:1,expectedRuntimeOutcome:'ChecksPassedNotVerified'},
      {id:'negative-history-persistence',maximumInitialGenerations:1,expectedRuntimeOutcome:'TestsFailed',
        deliberateFailureCriteria:['history:2','history:3']}],
    maximumRepairAdmissions:0,maximumActualGenerations:2,maximumModelAttemptsPerTask:3,
    requireDistinctNewProjects:true,requireDurableAdmissionBeforeInference:true,
    requireFreshSourceDiagnosticBeforeCoverage:true,requireIndependentBrowserOracle:true,
    requireSeparateMappingAndRuntimeAuthorization:true,
    state:'DRAFT_REQUIRES_LOCAL_VALIDATION_AND_SEPARATE_COMMISSIONING',
    actualInferenceRequested:false,cohortCommissioned:false,...flags()};
  return {plan,planSha256:sha(JSON.stringify(plan)),diagnostic};
}
function readPinned(file,hash){
  if(!path.isAbsolute(file)||!digest(hash))invalid();
  const stat=fs.lstatSync(file);
  if(!stat.isFile()||stat.isSymbolicLink()||stat.size<1||stat.size>2*1024*1024)invalid();
  const bytes=fs.readFileSync(file);
  if(bytes.length!==stat.size||sha(bytes)!==hash)invalid();
  return JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes));
}
function main(args){
  try{
    if(args.length!==4||Object.keys(process.env).some(k=>/^NODE_|^OPENSSL_(CONF|MODULES)$/i.test(k)&&process.env[k]))invalid();
    const [mode,file,hash,binding]=args;
    const value=readPinned(file,hash);
    if(mode==='diagnose'){
      const result=diagnoseSourcePackage(value,binding);
      console.log(JSON.stringify({...result,packageSha256:hash}));
      return result.disposition==='NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS'?0:2;
    }
    if(mode==='prepare'){
      console.log(JSON.stringify(prepareCohort(value,hash,binding)));
      return 0;
    }
    invalid();
  }catch{
    console.log(JSON.stringify({version,classification:'SOURCE_ONLY_CONTRACT_DIAGNOSTIC',
      disposition:'INPUT_INVALID',...flags()}));
    return 2;
  }
}
if(process.argv[1]&&path.resolve(process.argv[1])===fileURLToPath(import.meta.url))process.exitCode=main(process.argv.slice(2));
