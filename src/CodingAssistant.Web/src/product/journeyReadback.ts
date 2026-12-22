import { useCallback } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery, useProjectScope } from './scope';
import type { ActivityState } from './activity';
import { readInterview } from './Conversation';
import { readDecisions, readPlan } from './Planning';
import { readRun, readPolicy } from './Engineering';
import { readDelivery, readLead, readQa } from './Quality';
import { readTeam } from './TeamPanel';
import { readSession } from './TeamAuthorization';
import {
  readProposal,
  readCycles,
  readRecovery,
  readRecheck,
  recoveryRoot,
} from './repairReadback';
import { issuePage } from './issueModel';
import { deriveJourney, type JourneyEvidence } from './journeyModel';

// Share exact read keys with the workrooms. No separate polling loop,
// mutation, background navigation, or new authority store.
export function useJourney(activity: ActivityState) {
  const { projectId, mutationState, invalidate } = useProjectScope();
  const interview = useProjectQuery('interview', readInterview);
  const decisions = useProjectQuery('decisions', readDecisions);
  const planning = useProjectQuery('implementation-plan', readPlan);
  const run = useProjectQuery('latest-run', readRun);
  const delivery = useProjectQuery('delivery-evidence', readDelivery);
  const lead = useProjectQuery('latest-lead', readLead);
  const qa = useProjectQuery('latest-qa', readQa);
  const team = useProjectQuery('team', readTeam);
  const policy = useProjectQuery('delegation-policy', readPolicy);
  const collaboration = useProjectQuery('collaboration', readSession);
  const runId = run.value?.run.id ?? null;
  const proposal = useProjectQuery('repair-proposal', readProposal, !!runId);
  const cycles = useProjectQuery('repair-cycles', readCycles, !!runId);
  const current = cycles.value?.filter((c) => c.current) ?? [];
  const cy = current.length === 1 ? current[0] : null;
  const rootId =
    recoveryRoot(cycles.value ?? [], runId) ??
    (cy && !cy.grantId ? cy.proposalId : proposal.value?.current ? proposal.value.id : null);
  const readRoot = useCallback(
    (c: ProductClient, p: string, s: AbortSignal) => readRecovery(c, p, s, rootId!),
    [rootId],
  );
  const root = useProjectQuery('repair-root:' + String(rootId), readRoot, !!rootId);
  const cycleId = cy?.id ?? null;
  const readCheck = useCallback(
    (c: ProductClient, p: string, s: AbortSignal) => readRecheck(c, p, s, cycleId!),
    [cycleId],
  );
  const recheck = useProjectQuery(
    'repair-recheck:' + String(cycleId),
    readCheck,
    !!cy && cy.jobState === 'Succeeded' && cy.runStatus === 'Generated',
  );
  const readIssues = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      issuePage(
        await c.engineering('V9EngineeringIssues', p, s, { query: { runId: runId! } }),
        p,
        runId!,
      ),
    [runId],
  );
  const issues = useProjectQuery(
    'engineering-issues:' + String(runId),
    readIssues,
    !!runId &&
      run.value?.run.state === 'Generated' &&
      delivery.value?.summary.currentSource === true,
  );
  const queries = [
    interview,
    decisions,
    planning,
    run,
    delivery,
    lead,
    qa,
    team,
    policy,
    collaboration,
    proposal,
    cycles,
    root,
    recheck,
    issues,
  ];
  let evidence: JourneyEvidence;
  if (mutationState === 'uncertain') evidence = { kind: 'mutation-uncertain', projectId };
  else if (mutationState === 'busy') evidence = { kind: 'mutation-pending', projectId };
  else if (queries.some((q) => q.error) || activity.status === 'Stale')
    evidence = { kind: 'read-error', projectId };
  else if (
    queries.some((q) => q.loading) ||
    activity.projectId !== projectId ||
    !interview.value ||
    !decisions.value ||
    !planning.value ||
    !delivery.value ||
    !team.value
  )
    evidence = { kind: 'loading', projectId };
  else
    evidence = {
      kind: 'ready',
      projectId,
      interview: interview.value,
      decisions: decisions.value.decisions,
      planning: planning.value,
      run: run.value,
      delivery: delivery.value.summary,
      details: delivery.value.details,
      lead: lead.value,
      qa: qa.value,
      policy: policy.value,
      collaboration: collaboration.value,
      recovery: {
        proposal: proposal.value,
        cycles: cycles.value ?? [],
        root: rootId && root.value ? { proposalId: rootId, value: root.value } : null,
        recheck: cycleId ? { cycleId, value: recheck.value } : null,
        issues: issues.value,
      },
      activeRoles: team.value
        .filter((r) => r.leases.some((l) => l.state === 'Active'))
        .map((r) => r.role),
    };
  return { state: deriveJourney(projectId, evidence), evidence, reload: invalidate };
}
