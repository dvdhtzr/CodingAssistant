import {useState,useCallback} from 'react';
import {type ProductClient,ProductError} from './client';
import {useProjectQuery} from './scope';
import {useOwnerAction} from './ownerAction';
import {record,text} from './planningModel';
import {id,digest,flag,rows,nullable,distinct,date,sourcePath,noExecution,sameSource,type Run,type Delivery} from './engineeringModel';
import {safeInteger} from './model';
import {currentReview,type Review} from './qualityModel';
import {Issues} from './IssueWorkspace';

const classifications=['ImplementationDefect','NeedsVerification','SpecificationAmbiguity','PlanChangeRequired','NonBlockingImprovement'] as const;
function proposal(raw:unknown,p:string){
  const r=record(raw),snapshot=record(r.snapshot);if(snapshot.projectId!==p)throw Error('Wrong proposal project');
  noExecution(r,['executionEnabled','sourceWriteAuthorized']);
  const findings=rows(snapshot.findings,72,x=>{const f=record(x),ref=record(f.reference),finding=record(f.finding);const path=sourcePath(ref.path);
    if(finding.path!==path||finding.fileSha256!==ref.fileSha256||ref.reviewId!==snapshot.reviewId)throw Error('Wrong finding binding');
    return {issueId:digest(f.issueId),path,index:safeInteger(ref.findingIndex),severity:text(finding.severity,40),requirement:text(finding.requirement,4000),
      evidence:text(finding.evidence,8000),recommendation:text(finding.recommendation,4000),fileSha256:digest(ref.fileSha256),leaseId:id(ref.leaseId),responseSha256:digest(ref.responseSha256)};});
  distinct(findings.map(f=>f.path+':'+f.index));
  const decisions=rows(r.decisions,72,x=>{const d=record(x),path=sourcePath(d.path),index=safeInteger(d.findingIndex),classification=text(d.classification,80);
    if(!classifications.some(c=>c===classification)||!findings.some(f=>f.path===path&&f.index===index&&f.issueId===d.issueId))throw Error('Wrong classification binding');
    return {path,index,classification,rationale:text(d.rationale,500)};});
  distinct(decisions.map(d=>d.path+':'+d.index));
  const candidatePaths=rows(r.candidatePaths,12,sourcePath);distinct(candidatePaths);
  if(candidatePaths.some(p=>!decisions.some(d=>d.path===p&&d.classification==='ImplementationDefect')))throw Error('Ungrounded repair path');
  return {id:id(r.id),proposalSha256:digest(r.proposalSha256),triageSha256:digest(r.triageSha256),revision:safeInteger(r.revision),current:flag(r.current),
    reviewId:id(snapshot.reviewId),runId:id(snapshot.runId),sourceSha256:digest(snapshot.sourceSha256),lineageSha256:digest(snapshot.lineageSha256),
    planSha256:digest(snapshot.planSha256),origin:text(snapshot.origin,80),state:text(r.state,80),findings,decisions,candidatePaths};
}
type Proposal=ReturnType<typeof proposal>;
function cycle(raw:unknown,p:string){
  const r=record(raw);if(r.projectId!==p)throw Error('Wrong repair cycle project');noExecution(r,['executionEnabled','verified']);
  return {id:id(r.id),runId:id(r.runId),parentRunId:id(r.parentRunId),proposalId:id(r.proposalId),model:text(r.model,200),paths:rows(r.paths,3,sourcePath),
    parentSourceSha256:digest(r.parentSourceSha256),sourceSha256:digest(r.sourceSha256),bindingSha256:digest(r.bindingSha256),jobState:text(r.jobState,80),
    runStatus:text(r.runStatus,80),phase:text(r.phase,100),errorCode:nullable(r.errorCode,x=>text(x,120)),current:flag(r.current),createdUtc:date(r.createdUtc),stagedProtocol:r.stagedProtocol==null?null:text(r.stagedProtocol,80),grantId:r.grantId==null?null:id(r.grantId)};
}
type Cycle=ReturnType<typeof cycle>;
const readProposal=async(c:ProductClient,p:string,s:AbortSignal)=>nullable(record(await c.engineering('V9LatestRepair',p,s)).snapshot,v=>proposal(v,p));
const readCycles=async(c:ProductClient,p:string,s:AbortSignal)=>rows(record(await c.engineering('V9RepairCycles',p,s)).cycles,1000,v=>cycle(v,p));
function recheck(raw:unknown,cycleId:string,recheckId?:string){
  const r=record(raw);if(r.cycleId!==cycleId||(recheckId!==undefined&&r.id!==recheckId))throw Error('Wrong recheck identity');
  return {id:id(r.id),state:text(r.state,80),findings:r.findings===null?null:rows(r.findings,72,x=>{const f=record(x);return {reviewId:id(f.reviewId),index:safeInteger(f.findingIndex),
    path:sourcePath(f.path),origin:text(f.origin,80),gate:text(f.gate,80),verdict:text(f.verdict,80),state:text(f.state,80),
    receipt:f.receipt==null?null:(()=>{const r=record(f.receipt);return {leaseId:id(r.leaseId),model:text(r.model,200),modelDigest:digest(r.modelDigest),proposalSha256:digest(r.proposalSha256),responseSha256:digest(r.responseSha256),rationale:text(r.rationale,8000)};})(),observation:f.observation==null?null:(()=>{const o=record(f.observation);return {leaseId:id(o.leaseId),model:text(o.model,200),modelDigest:digest(o.modelDigest),referenceSha256:digest(o.referenceSha256),responseSha256:digest(o.responseSha256),sourceSha256:digest(o.sourceSha256),childLineageSha256:digest(o.childLineageSha256)};})()};})};
}
function FindingTriage({finding,disabled,submit}:{finding:Proposal['findings'][number];disabled:boolean;submit:(classification:string,rationale:string)=>void}){
  const [classification,setClassification]=useState(''),[rationale,setRationale]=useState('');
  return <form onSubmit={e=>{e.preventDefault();if(classification&&rationale.trim().length>=12&&!disabled)submit(classification,rationale.trim());}}>
    <label>Classification<select value={classification} onChange={e=>setClassification(e.target.value)} disabled={disabled}><option value="">Select classification</option>{classifications.map(c=><option key={c}>{c}</option>)}</select></label>
    <label>Rationale<textarea value={rationale} onChange={e=>setRationale(e.target.value)} minLength={12} maxLength={500} rows={3} disabled={disabled}/></label>
    <button disabled={disabled||!classification||rationale.trim().length<12}>Record classification</button>
  </form>;
}
async function readRecovery(c:ProductClient,p:string,s:AbortSignal,proposalId:string){
  const r=record(await c.engineering('V9RepairRecovery',p,s,{path:{proposalId}})),d=record(r.decision);
  const latestRunId=nullable(r.latestRunId,id),latestSourceSha256=nullable(r.latestSourceSha256,digest);
  if((latestRunId===null)!==(latestSourceSha256===null))throw Error('Incomplete recovery source identity');
  return {outcomes:rows(r.outcomes,1000,x=>text(x,80)),cycleInFlight:flag(r.cycleInFlight),alternateStrategyUsed:flag(r.alternateStrategyUsed),
    action:text(d.action,80),reason:text(d.reason,100),stopped:r.stopped===null?null:text(record(r.stopped).reason,100),latestRunId,latestSourceSha256};
}
function Recovery({proposalId}:{proposalId:string}){
  const read=useCallback((c:ProductClient,p:string,s:AbortSignal)=>readRecovery(c,p,s,proposalId),[proposalId]);
  const q=useProjectQuery('repair-recovery:'+proposalId,read);
  return <section><h4>Recovery readback</h4>{q.error&&<p role="alert">{q.error}</p>}{q.value&&<><p>{q.value.action} · {q.value.reason} · Outcomes: {q.value.outcomes.join(', ')||'None'}{q.value.stopped?' · Stopped: '+q.value.stopped:''}</p>
    {q.value.latestRunId&&<p className="digest">Latest child {q.value.latestRunId} · Source {q.value.latestSourceSha256}</p>}</>}</section>;
}
function recoveryRoot(cycles:Cycle[],runId:string|null){
  if(!runId)return null;
  const current=cycles.filter(c=>c.current&&c.runId===runId&&c.jobState==='Succeeded'&&c.runStatus==='Generated'&&!c.grantId);
  if(current.length!==1)return null;
  let root=current[0];const seen=new Set<string>();
  for(;;){
    if(seen.has(root.id)||root.grantId)return null;
    seen.add(root.id);
    const parents=cycles.filter(c=>c.runId===root.parentRunId);
    if(parents.length===0)return root.proposalId;
    if(parents.length!==1||parents[0].jobState!=='Succeeded')return null;
    root=parents[0];
  }
}
async function readSuccessor(c:ProductClient,p:string,s:AbortSignal,cy:Cycle){
  const r=record(await c.engineering('V9StagedSuccessorPreview',p,s,{path:{cycleId:cy.id}}));
  if(r.projectId!==p||r.failedCycleId!==cy.id||r.failedChildRunId!==cy.runId||r.failedBindingSha256!==cy.bindingSha256||
      r.parentRunId!==cy.parentRunId||r.parentSourceSha256!==cy.parentSourceSha256||r.proposalId!==cy.proposalId||r.model!==cy.model)throw Error('Wrong staged successor evidence');
  const paths=rows(r.paths,3,sourcePath);distinct(paths);
  if(paths.length<2||JSON.stringify([...paths].sort())!==JSON.stringify([...cy.paths].sort()))throw Error('Wrong successor path scope');
  const confirmation=text(r.confirmation,98);
  if(!/^AUTHORIZE STAGED REPAIR SUCCESSOR [a-f0-9]{64}$/.test(confirmation))throw Error('Invalid successor confirmation');
  return {failedCycleId:cy.id,failedChildRunId:cy.runId,failedBindingSha256:cy.bindingSha256,failedEvidenceSha256:digest(r.failedEvidenceSha256),
    parentRunId:cy.parentRunId,parentSourceSha256:cy.parentSourceSha256,proposalId:cy.proposalId,proposalSha256:digest(r.proposalSha256),
    triageSha256:digest(r.triageSha256),triageRevision:safeInteger(r.triageRevision,1),paths,model:cy.model,modelDigest:digest(r.modelDigest),confirmation};
}
function SuccessorPanel({cy,blocked,onBusy,reload,onClose}:{cy:Cycle;blocked:boolean;onBusy:(busy:boolean)=>void;reload:()=>void;onClose:()=>void}){
  const read=useCallback((c:ProductClient,p:string,s:AbortSignal)=>readSuccessor(c,p,s,cy),[cy.id,cy.runId,cy.bindingSha256,cy.parentRunId,cy.parentSourceSha256,cy.proposalId,cy.model,cy.paths.join(':')]);
  const q=useProjectQuery('staged-successor:'+cy.id,read);
  const action=useOwnerAction(onBusy,reload);
  const [confirmed,setConfirmed]=useState('');
  const previewBinding=q.value?JSON.stringify(q.value):'';
  const eligible=cy.current&&cy.jobState==='Failed'&&cy.runStatus==='Failed'&&cy.errorCode==='MODEL_OUTPUT_REJECTED'&&!cy.stagedProtocol&&!cy.grantId;
  const disabled=blocked||q.loading||!!q.error||action.busy||action.uncertain||!eligible;
  const readback=(s:AbortSignal)=>Promise.all([readCycles(action.client,action.projectId,s),readProposal(action.client,action.projectId,s)]);
  function admit(){
    if(disabled||!previewBinding||confirmed!==previewBinding||!q.value)return;
    const exact=q.value;setConfirmed('');
    void action.run(async s=>{
      const fresh=await read(action.client,action.projectId,s);
      if(JSON.stringify(fresh)!==JSON.stringify(exact))throw Error('Successor evidence changed since review');
      const result=cycle(await action.client.engineering('V9StartRepairCycle',action.projectId,s,{body:{proposalId:exact.proposalId,
        proposalSha256:exact.proposalSha256,triageSha256:exact.triageSha256,triageRevision:exact.triageRevision,paths:exact.paths,
        ownerAuthorized:true,strategy:'Primary',stagedProtocol:'static-web-staged-repair-v1',failedCycleId:exact.failedCycleId,
        successorConfirmation:exact.confirmation}}),action.projectId);
      if(result.id===cy.id||result.runId===cy.runId||result.parentRunId!==exact.parentRunId||result.parentSourceSha256!==exact.parentSourceSha256||
        result.proposalId!==exact.proposalId||result.model!==exact.model||result.stagedProtocol!=='static-web-staged-repair-v1'||
        JSON.stringify([...result.paths].sort())!==JSON.stringify([...exact.paths].sort()))throw Error('Successor response differs from reviewed scope');
    },readback);
  }
  return <section className="confirmation"><h4>Exact staged successor preview</h4><p>One new source-only sibling repair from the retained reviewed parent. The failed child is not retried or modified. No execution consent.</p>
    {q.loading&&<p role="status">Reading retained failure evidence…</p>}{q.error&&<p role="alert">{q.error} No successor authority established.</p>}{action.error&&<p role="alert">{action.error}</p>}
    {q.value&&<><p>{q.value.paths.join(', ')} · {q.value.model}</p><p className="digest">Failed cycle {q.value.failedCycleId} · Child {q.value.failedChildRunId} · Binding {q.value.failedBindingSha256}</p>
      <p className="digest">Failure evidence {q.value.failedEvidenceSha256} · Parent {q.value.parentRunId} · Source {q.value.parentSourceSha256}</p>
      <p className="digest">Proposal {q.value.proposalSha256} · Triage r{q.value.triageRevision} {q.value.triageSha256} · Model digest {q.value.modelDigest}</p>
      <p className="digest">{q.value.confirmation}</p>
      <label className="choice-row"><input type="checkbox" checked={!!previewBinding&&confirmed===previewBinding} disabled={disabled} onChange={e=>setConfirmed(e.target.checked?previewBinding:'')}/>I authorize this exact staged successor only.</label>
      <button className="primary" disabled={disabled||!previewBinding||confirmed!==previewBinding} onClick={admit}>Authorize exact staged successor</button></>}
    {action.uncertain&&<button disabled={action.busy} onClick={()=>void action.reconcile(readback)}>Reconcile saved repair state</button>}
    <button disabled={action.busy} onClick={onClose}>Close successor preview</button></section>;
}
function RecheckPanel({cycle:cy,run,delivery,onBusy}:{cycle:Cycle;run:Run|null;delivery:Delivery|null;onBusy:(busy:boolean)=>void}){
  const read=useCallback(async(c:ProductClient,p:string,s:AbortSignal)=>{
    let latest;
    try{latest=recheck(await c.engineering('V9LatestRecheck',p,s,{path:{cycleId:cy.id}}),cy.id);}
    catch(e){if(e instanceof ProductError&&e.status===404)return null;throw e;}
    return recheck(await c.engineering('V9HistoricalRecheck',p,s,{path:{cycleId:cy.id,recheckId:latest.id}}),cy.id,latest.id);
  },[cy.id]);
  const q=useProjectQuery('repair-recheck:'+cy.id,read);
  const action=useOwnerAction(onBusy,q.reload);
  const [confirm,setConfirm]=useState('');
  const eligible=cy.current&&cy.jobState==='Succeeded'&&cy.runStatus==='Generated'&&!!run&&!!delivery&&sameSource(run,delivery)&&delivery.currentSource&&
    run.run.id===cy.runId&&delivery.sourceSha256===cy.sourceSha256&&!!delivery.lineageSha256;
  const disabled=q.loading||!!q.error||action.busy||action.uncertain;
  const binding=cy.bindingSha256+':'+(delivery?.lineageSha256??'');
  return <div><h4>Independent recheck</h4>{q.error&&<p role="alert">{q.error}</p>}{action.error&&<p role="alert">{action.error}</p>}
    {q.value?<><p>{q.value.state} · Recheck {q.value.id}</p>{q.value.findings?.map(f=><details key={f.reviewId+':'+f.index}><summary>{f.path} · {f.gate} · {f.verdict} · {f.state}</summary>
      <p>{f.origin} · Review {f.reviewId} · Finding {f.index}</p>{f.receipt&&<pre className="saved-text">{JSON.stringify(f.receipt,null,2)}</pre>}{f.observation&&<pre className="saved-text">{JSON.stringify(f.observation,null,2)}</pre>}</details>)}</>:<p>No recheck readback for this exact cycle.</p>}
    {eligible&&!q.value&&<button disabled={disabled||!!confirm} onClick={()=>setConfirm(binding)}>Review recheck admission</button>}
    {confirm&&<div className="confirmation"><p>Authorize an independent recheck of this exact repair child? This is not runtime verification or automatic issue closure.</p><p className="digest">{confirm}</p>
      <button className="primary" disabled={disabled||!eligible||binding!==confirm||!!q.value} onClick={()=>{setConfirm('');void action.run(async s=>recheck(await action.client.engineering('V9StartRecheck',action.projectId,s,{path:{cycleId:cy.id},body:{ownerAuthorized:true}}),cy.id),s=>read(action.client,action.projectId,s));}}>Authorize recheck</button><button onClick={()=>setConfirm('')}>Cancel</button></div>}
    <button disabled={action.busy} onClick={()=>void action.reconcile(s=>read(action.client,action.projectId,s))}>Refresh recheck</button></div>;
}

export function RepairWorkspace({onBusy,run,delivery,lead,qa,onHistorical}:{onBusy:(busy:boolean)=>void;run:Run|null;delivery:Delivery|null;lead:Review|null;qa:Review|null;onHistorical:(id:string)=>void}){
  const p=useProjectQuery('repair-proposal',readProposal),cycles=useProjectQuery('repair-cycles',readCycles);
  const action=useOwnerAction(onBusy,()=>{p.reload();cycles.reload();});
  const readback=(s:AbortSignal)=>Promise.all([readProposal(action.client,action.projectId,s),readCycles(action.client,action.projectId,s)]);
  const [chosen,setChosen]=useState<string[]>([]),[confirm,setConfirm]=useState<{binding:string;paths:string[];staged?:boolean;alternateRoot?:string}|null>(null),[stop,setStop]=useState(''),[openRecheck,setOpenRecheck]=useState(''),[openSuccessor,setOpenSuccessor]=useState('');
  const prop=p.value,disabled=p.loading||cycles.loading||!!p.error||!!cycles.error||action.busy||action.uncertain;
  const eligible=!!prop&&!!run&&!!delivery&&sameSource(run,delivery)&&delivery.currentSource&&prop.current&&prop.runId===run.run.id&&
    prop.sourceSha256===delivery.sourceSha256&&prop.lineageSha256===delivery.lineageSha256&&prop.planSha256===run.run.planSha256;
  const inFlight=cycles.value?.some(c=>['Queued','Admitted','Running'].includes(c.jobState))??false;
  const paths=chosen.filter(x=>prop?.candidatePaths.includes(x));
  const root=recoveryRoot(cycles.value??[],run?.run.id??null);
  const readRoot=useCallback((c:ProductClient,p:string,s:AbortSignal)=>root?readRecovery(c,p,s,root):Promise.resolve(null),[root]);
  const recovery=useProjectQuery('repair-root:'+String(root),readRoot);
  const alternate=!!root&&!!recovery.value&&!recovery.loading&&!recovery.error&&recovery.value.action==='ChangeStrategy'&&
    !recovery.value.alternateStrategyUsed&&!recovery.value.cycleInFlight&&!recovery.value.stopped&&!!prop&&prop.origin==='LeadSoftwareEngineer'&&
    recovery.value.latestRunId===prop.runId&&recovery.value.latestSourceSha256===prop.sourceSha256&&!!lead&&lead.id===prop.reviewId&&
    lead.state==='Reviewed'&&currentReview(lead,run,delivery);
  function propose(r:Review,kind:'lead'|'qa'){
    if(disabled||!currentReview(r,run,delivery)||r.state!=='Reviewed')return;
    setChosen([]);setConfirm(null);void action.run(async s=>proposal(await action.client.engineering('V9ProposeRepair',action.projectId,s,{body:{qaReviewId:kind==='qa'?r.id:null,leadReviewId:kind==='lead'?r.id:null}}),action.projectId),readback);
  }
  const canStage=!!run&&run.files.some(f=>f.path==='index.html')&&run.files.some(f=>f.path==='app.js')&&run.files.every(f=>/\.(html|js|css|json)$/.test(f.path))&&run.files.reduce((n,f)=>n+f.content.length,0)<=48000;
  function admit(){
    if(disabled||!eligible||!prop||inFlight||!confirm||confirm.binding!==prop.proposalSha256+':'+prop.triageSha256+':'+prop.revision||
        confirm.paths.length<1||confirm.paths.length>3||confirm.paths.some(p=>!prop.candidatePaths.includes(p))||(confirm.staged&&(!canStage||confirm.paths.length<2||!run?.files.every(f=>typeof f.sha256==='string')||confirm.paths.some(p=>!run?.files.some(f=>f.path===p)))))return;
    if(confirm.alternateRoot&&(!alternate||confirm.alternateRoot!==root||confirm.staged))return;
    const exact=confirm;setConfirm(null);setChosen([]);
    void action.run(async s=>{
      if(exact.alternateRoot){
        const fresh=await readRecovery(action.client,action.projectId,s,exact.alternateRoot);
        const current=await readProposal(action.client,action.projectId,s);
        if(fresh.action!=='ChangeStrategy'||fresh.alternateStrategyUsed||fresh.cycleInFlight||fresh.stopped||fresh.latestRunId!==prop.runId||
          fresh.latestSourceSha256!==prop.sourceSha256||!current?.current||current.id!==prop.id||current.proposalSha256!==prop.proposalSha256||
          current.triageSha256!==prop.triageSha256||current.revision!==prop.revision)throw Error('Alternate preparation changed since review');
      }
      return cycle(await action.client.engineering('V9StartRepairCycle',action.projectId,s,{body:{proposalId:prop.id,proposalSha256:prop.proposalSha256,
        triageSha256:prop.triageSha256,triageRevision:prop.revision,paths:exact.paths,ownerAuthorized:true,strategy:exact.alternateRoot?'Alternate':'Primary',
        ...(exact.staged?{stagedProtocol:'static-web-staged-repair-v1'}:{})}}),action.projectId);
    },readback);
  }
  return <section className="next-step"><div className="section-heading"><h3>Repair and independent recheck</h3><button disabled={action.busy} onClick={()=>void action.reconcile(readback)}>Refresh repair evidence</button></div>
    {(p.error||cycles.error)&&<p role="alert">{p.error||cycles.error}</p>}{action.error&&<p role="alert" className="error">{action.error}</p>}
    {run?.run.state==='Generated'&&<Issues key={run.run.id} run={run} current={run} delivery={delivery} onBusy={onBusy}/>}
    {([['lead',lead],['qa',qa]] as const).map(([kind,r])=>r&&<button key={kind} disabled={disabled||inFlight||!currentReview(r,run,delivery)||r.state!=='Reviewed'||!r.reports.some(f=>f.findings.length)} onClick={()=>propose(r,kind)}>Prepare {kind==='lead'?'Lead':'QA'} finding proposal</button>)}
    {prop&&<article className="planning-card"><h4>Repair proposal · {prop.state} · r{prop.revision}</h4><p>{prop.origin} · {eligible?'Current exact source':'Historical or stale'}</p>
      <p className="digest">{prop.proposalSha256} · Triage {prop.triageSha256}</p>
      {prop.findings.map(f=>{const d=prop.decisions.find(x=>x.path===f.path&&x.index===f.index);return <details key={f.path+':'+f.index}><summary>{f.severity} · {f.path} · {d?.classification??'Needs classification'}</summary>
        <p>{f.requirement}</p><pre className="saved-text">{f.evidence}</pre><p>{f.recommendation}</p><p className="digest">Lease {f.leaseId} · Response {f.responseSha256}</p>
        {d?<p>{d.classification}: {d.rationale}</p>:<FindingTriage disabled={disabled||!eligible||inFlight} finding={f} submit={(classification,rationale)=>void action.run(async s=>proposal(await action.client.engineering('V9ClassifyRepair',action.projectId,s,{path:{proposalId:prop.id},body:{proposalSha256:prop.proposalSha256,expectedRevision:prop.revision,path:f.path,index:f.index,classification,rationale}}),action.projectId),readback)}/>}</details>;})}
      <fieldset disabled={disabled||!eligible||inFlight||prop.state!=='Classified'||!!confirm}><legend>Choose exact defect paths (one to three)</legend>
        {prop.candidatePaths.map(path=><label className="choice-row" key={path}><input type="checkbox" checked={paths.includes(path)} disabled={!paths.includes(path)&&paths.length>=3} onChange={e=>setChosen(old=>e.target.checked?[...old.filter(x=>prop.candidatePaths.includes(x)),path]:old.filter(x=>x!==path))}/>{path}</label>)}
        <button className="primary" disabled={!paths.length} onClick={()=>setConfirm({binding:prop.proposalSha256+':'+prop.triageSha256+':'+prop.revision,paths:[...paths]})}>Review bounded repair</button>{canStage&&<button disabled={paths.length<2} onClick={()=>setConfirm({binding:prop.proposalSha256+':'+prop.triageSha256+':'+prop.revision,paths:[...paths],staged:true})}>Review staged static-web repair</button>}{alternate&&root&&<button disabled={!paths.length} onClick={()=>setConfirm({binding:prop.proposalSha256+':'+prop.triageSha256+':'+prop.revision,paths:[...paths],alternateRoot:root})}>Review alternate repair strategy</button>}</fieldset>
      {confirm&&<div className="confirmation"><p>{confirm.staged?'Request staged static-web repair of exactly these paths? Host validates static-web eligibility and stages replacements before a complete commit.':confirm.alternateRoot?'Authorize one alternate source-only repair of exactly these paths from the independently reviewed current child?':'Authorize one primary source-only repair of exactly these paths?'} Findings remain open. No execution consent.</p><p>{confirm.paths.join(', ')}</p><p className="digest">{confirm.binding}</p>
        <button className="primary" disabled={disabled||!eligible||inFlight||(!!confirm.alternateRoot&&(!alternate||confirm.alternateRoot!==root))||confirm.binding!==prop.proposalSha256+':'+prop.triageSha256+':'+prop.revision} onClick={admit}>Authorize exact repair</button><button onClick={()=>setConfirm(null)}>Cancel</button></div>}
      {root&&root!==prop.id&&<><h4>Origin recovery</h4><Recovery key={root} proposalId={root}/>{recovery.value?.action==='ChangeStrategy'&&!alternate&&<p className="muted">Awaiting a current, independently reviewed child proposal for alternate preparation.</p>}</>}
      <Recovery key={prop.id} proposalId={prop.id}/></article>}
    {cycles.value?.map(c=><article className="planning-card" key={c.id}><h4>Repair cycle · {c.jobState} · {c.runStatus}</h4><p>{c.paths.join(', ')} · {c.model}{c.stagedProtocol?' · '+c.stagedProtocol:''}</p><p className="digest">{c.bindingSha256}</p>{c.errorCode&&<p className="error">{c.errorCode}</p>}
      <button onClick={()=>onHistorical(c.parentRunId)}>Read parent source</button><button onClick={()=>onHistorical(c.runId)}>Read child source</button>
      {c.current&&c.jobState==='Failed'&&c.runStatus==='Failed'&&c.errorCode==='MODEL_OUTPUT_REJECTED'&&!c.stagedProtocol&&!c.grantId&&c.paths.length>=2&&openSuccessor!==c.id&&<button disabled={disabled||inFlight} onClick={()=>setOpenSuccessor(c.id)}>Inspect staged successor eligibility</button>}
      {openSuccessor===c.id&&<SuccessorPanel key={c.id} cy={c} blocked={disabled||inFlight} onBusy={onBusy} reload={()=>{p.reload();cycles.reload();}} onClose={()=>setOpenSuccessor('')}/>}
      {['Queued','Running'].includes(c.jobState)&&<button disabled={disabled} onClick={()=>setStop(c.id)}>Review stop repair</button>}
      {stop===c.id&&<div className="confirmation"><p>Stop this exact repair cycle?</p><button disabled={disabled} onClick={()=>{setStop('');void action.run(async s=>cycle(await action.client.engineering('V9CancelRepairCycle',action.projectId,s,{path:{cycleId:c.id}}),action.projectId),readback);}}>Confirm stop</button><button onClick={()=>setStop('')}>Cancel</button></div>}
      <button onClick={()=>setOpenRecheck(old=>old===c.id?'':c.id)}>{openRecheck===c.id?'Hide':'Inspect'} independent recheck</button>{openRecheck===c.id&&<RecheckPanel cycle={c} run={run} delivery={delivery} onBusy={onBusy}/>}</article>)}
  </section>;
}
