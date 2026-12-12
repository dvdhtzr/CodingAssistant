import type {ProductClient} from './client';
import {useProjectQuery,useProjectScope} from './scope';
import type {ActivityState} from './activity';
import {readInterview} from './Conversation';
import {readDecisions,readPlan} from './Planning';
import {readRun,readPolicy} from './Engineering';
import {readDelivery,readLead,readQa} from './Quality';
import {readTeam} from './TeamPanel';
import {readSession} from './TeamAuthorization';
import {readProposal,readCycles,readRecovery,readRecheck,recoveryRoot} from './repairReadback';
import {issuePage} from './issueModel';
import {deriveJourney,type JourneyEvidence,type RecoveryEvidence} from './journeyModel';

// All operations here are authenticated GETs. No action is dispatched by a read.
// Reuse the workrooms' validators rather than introducing parallel wire models.
// Each read is scoped to the same project; the pure projection checks exact joins.
export async function readJourney(client:ProductClient,projectId:string,signal:AbortSignal){
  const [interview,decisions,planning,run,delivery,lead,qa,team,policy,collaboration]=await Promise.all([
    readInterview(client,projectId,signal),readDecisions(client,projectId,signal),readPlan(client,projectId,signal),
    readRun(client,projectId,signal),readDelivery(client,projectId,signal),readLead(client,projectId,signal),
    readQa(client,projectId,signal),readTeam(client,projectId,signal),readPolicy(client,projectId,signal),readSession(client,projectId,signal)]);
  let recovery:RecoveryEvidence={proposal:null,cycles:[],recheck:null,root:null,issues:null};
  if(run){
    const [proposal,cycles]=await Promise.all([readProposal(client,projectId,signal),readCycles(client,projectId,signal)]);
    const current=cycles.filter(c=>c.current);
    if(current.length>1)throw Error('Ambiguous current repair cycle');
    const cy=current[0];
    const rootId=recoveryRoot(cycles,run.run.id)??(cy&&!cy.grantId?cy.proposalId:proposal?.current?proposal.id:null);
    const [recheck,root,issues]=await Promise.all([
      cy&&cy.jobState==='Succeeded'&&cy.runStatus==='Generated'?readRecheck(client,projectId,signal,cy.id):Promise.resolve(null),
      rootId?readRecovery(client,projectId,signal,rootId):Promise.resolve(null),
      run.run.state==='Generated'&&delivery.summary.currentSource?
        client.engineering('V9EngineeringIssues',projectId,signal,{query:{runId:run.run.id}}).then(raw=>issuePage(raw,projectId,run.run.id)):Promise.resolve(null)]);
    recovery={proposal,cycles,recheck:cy?{cycleId:cy.id,value:recheck}:null,root:rootId&&root?{proposalId:rootId,value:root}:null,issues};
  }
  const evidence:JourneyEvidence={kind:'ready',projectId,interview,decisions:decisions.decisions,planning,run,
    delivery:delivery.summary,details:delivery.details,lead,qa,recovery,policy,collaboration,
    activeRoles:team.filter(r=>r.leases.some(l=>l.state==='Active')).map(r=>r.role)};
  return evidence;
}

// A cached last-successful projection is never action eligibility during a fresh
// read or after a failed read. Scope cancellation and event invalidation are reused.
export function useJourney(activity:ActivityState){
  const {mutationState}=useProjectScope();
  const q=useProjectQuery('guided-journey',readJourney);
  const evidence:JourneyEvidence=mutationState==='uncertain'?{kind:'mutation-uncertain',projectId:q.projectId}:
    mutationState==='busy'?{kind:'mutation-pending',projectId:q.projectId}:
    q.error||activity.status==='Stale'?{kind:'read-error',projectId:q.projectId}:
    q.loading||!q.value||activity.projectId!==q.projectId?{kind:'loading',projectId:q.projectId}:q.value;
  return {state:deriveJourney(q.projectId,evidence),evidence,reload:q.reload};
}
