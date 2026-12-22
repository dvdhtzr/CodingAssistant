import { invocationGroups } from './debugger.ts';
import { operationalTrace, roles, type ActivityEvent, type Lease } from './observation.ts';

export const workflowActors = [...roles, ['HumanOwner', 'Human owner'], ['Host', 'Host']] as const;
export type WorkflowMode = 'timeline' | 'flow' | 'sequence';
export type PaneMode = 'normal' | 'workspace' | 'inspector';
export interface WorkspaceLayout {
  width: number;
  collapsed: boolean;
  pane: PaneMode;
}
export const defaultLayout: WorkspaceLayout = { width: 2, collapsed: false, pane: 'normal' };
export function readWorkspaceLayout(raw: string | null): WorkspaceLayout {
  try {
    const value = JSON.parse(raw ?? 'null');
    if (
      value &&
      [1, 2, 3, 4].includes(value.width) &&
      typeof value.collapsed === 'boolean' &&
      ['normal', 'workspace', 'inspector'].includes(value.pane) &&
      !(value.collapsed && value.pane === 'inspector')
    )
      return { width: value.width, collapsed: value.collapsed, pane: value.pane };
  } catch {
    /* Optional presentation preference only. */
  }
  return { ...defaultLayout };
}

const actors = new Set<string>(workflowActors.map(([id]) => id));
// Closed vocabulary of persisted handoffs and communication decisions. A recipient
// alone is not enough: inference, diagnostics and unrelated events are not messages.
const handoffs = new Set([
  'SpecificationHandoff',
  'ArchitectureProposalSaved',
  'PlanProposed',
  'PlanApproved',
  'TaskAssignment',
  'TaskCompleted',
  'EngineeringSubpackageStarted',
  'EngineeringSubpackageCompleted',
  'QaReceivedEngineerInspectionEvidence',
  'RepairRunAdmitted',
  'RepairQaRunning',
  'WorkPlanRevised',
  'ClarificationRequested',
  'ClarificationProvided',
  'Recommendation',
  'BlockerRaised',
  'ReviewRequested',
  'FindingRaised',
  'FindingChallenged',
  'RepairRequested',
  'CompletionRequested',
]);
export interface WorkflowEdge {
  sequence: number;
  from: string;
  to: string;
  classification: 'recorded-handoff' | 'recorded-proposal';
  referenceType: string;
  referenceId: string;
}
export type HandoffMetadata = Pick<ActivityEvent, 'sequence' | 'actor' | 'origin' | 'kind'> &
  Partial<Pick<ActivityEvent, 'toActor' | 'referenceType' | 'referenceId'>>;
// Shared with the product floor. Only explicit, bounded Host metadata is used;
// neither temporal adjacency nor a model's proposal establishes authority.
export function recordedWorkflowEdge(
  event: HandoffMetadata,
  identityConflict = false,
): WorkflowEdge | null {
  return !identityConflict &&
    Number.isSafeInteger(event.sequence) &&
    event.sequence > 0 &&
    actors.has(event.actor) &&
    (event.origin === 'HostObservation' || event.origin === 'AgentProposal') &&
    handoffs.has(event.kind) &&
    typeof event.toActor === 'string' &&
    actors.has(event.toActor) &&
    event.actor !== event.toActor &&
    typeof event.referenceType === 'string' &&
    event.referenceType.length > 0 &&
    event.referenceType.length <= 60 &&
    typeof event.referenceId === 'string' &&
    event.referenceId.length > 0 &&
    event.referenceId.length <= 200
    ? {
        sequence: event.sequence,
        from: event.actor,
        to: event.toActor,
        classification:
          event.origin === 'HostObservation' ? 'recorded-handoff' : 'recorded-proposal',
        referenceType: event.referenceType,
        referenceId: event.referenceId,
      }
    : null;
}

export interface WorkflowRecord {
  event: ActivityEvent;
  edge: WorkflowEdge | null;
  stage: string | null;
  invocationId: string | null;
  round: number | null;
  attempt: number | null;
  outcome: string | null;
  identityConflict: boolean;
}
export interface WorkflowProjection {
  records: WorkflowRecord[];
  rejected: number;
  scopeUnavailable: boolean;
}
export function workflowProjection(
  projectId: string,
  snapshotProjectId: string,
  events: readonly ActivityEvent[],
  leases: ReadonlyMap<string, Lease>,
): WorkflowProjection {
  if (!/^[a-f0-9]{32}$/.test(projectId) || projectId !== snapshotProjectId)
    return { records: [], rejected: 0, scopeUnavailable: true };
  const counts = new Map<number, number>();
  for (const event of events) counts.set(event.sequence, (counts.get(event.sequence) ?? 0) + 1);
  const valid = events.filter(
    (event) =>
      Number.isSafeInteger(event.sequence) &&
      event.sequence > 0 &&
      counts.get(event.sequence) === 1 &&
      actors.has(event.actor) &&
      (event.origin === 'HostObservation' || event.origin === 'AgentProposal'),
  );
  const validSet = new Set(valid);
  const conflictedInvocations = new Set(
    events
      .filter(
        (event) =>
          !validSet.has(event) &&
          event.kind === 'ObservatoryInvocationObserved' &&
          event.referenceType === 'ObservatoryInvocation',
      )
      .map((event) => event.referenceId),
  );
  const groups = new Map(invocationGroups(valid, leases).map((group) => [group.id, group]));
  const records = valid
    .map((event) => {
      const trace = operationalTrace(event);
      const group = event.referenceId && trace ? groups.get(event.referenceId) : undefined;
      const identityConflict =
        group?.identityConflict === true ||
        (trace !== null && conflictedInvocations.has(event.referenceId)) ||
        (event.kind === 'ObservatoryInvocationObserved' && !trace);
      const edge = recordedWorkflowEdge(event, identityConflict);
      return {
        event,
        edge,
        stage: trace?.stage ?? null,
        invocationId: !identityConflict && trace ? event.referenceId : null,
        round: trace?.round ?? null,
        attempt: trace?.attempt ?? null,
        outcome: identityConflict
          ? 'Conflicting or invalid invocation evidence'
          : (group?.outcome ?? null),
        identityConflict,
      };
    })
    .sort((a, b) => a.event.sequence - b.event.sequence);
  return { records, rejected: events.length - valid.length, scopeUnavailable: false };
}
