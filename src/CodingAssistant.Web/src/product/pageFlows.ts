import {
  emptyFlow,
  taskState,
  type Flow,
  type FlowColumn,
  type FlowEdge,
  type FlowFact,
  type FlowNode,
  type FlowState,
} from './flowModel.ts';
import type { Message, Run } from './engineeringModel.ts';
import type { Review } from './qualityModel.ts';
import type { Cycle } from './repairReadback.ts';
import type { Activity } from './model.ts';
import { hubRole, roleDisplayNameOrRaw } from './flowNames.ts';

const short = (hash: string | null | undefined) => (hash ? hash.slice(0, 8) : undefined);
const clip = (text: string, max = 46) =>
  text.length > max ? text.slice(0, max - 1).trimEnd() + '…' : text;

/** Builds the inspector's lines, dropping any whose value the readback does not have.
 * A fact with nothing behind it is left out rather than shown as blank or guessed. */
function facts(...rows: (readonly [string, unknown])[]): FlowFact[] {
  const out: FlowFact[] = [];
  for (const [label, value] of rows) {
    if (value === null || value === undefined || value === '') continue;
    out.push({ label, value: String(value) });
  }
  return out;
}

/** A saved run or review state, as the canvas shows it. A state the host has not used
 * before is reported as unavailable rather than guessed into a familiar one. */
export function recordState(state: string): FlowState {
  if (state === 'Completed' || state === 'Generated' || state === 'Reviewed') return 'COMPLETE';
  if (state === 'Running') return 'ACTIVE';
  if (state === 'Pending') return 'NOT STARTED';
  if (state === 'Failed' || state === 'Interrupted' || state === 'Stopped') return 'BLOCKED';
  return 'UNAVAILABLE';
}

/** Engineering: the run, the tasks it recorded, the source each task wrote, and the
 * return to the Product Owner.
 *
 * The task edges are the run's own ordinal order and are labelled as that. The host
 * records no dependency graph between tasks, so none is drawn: an edge here would be an
 * invented relationship. */
export function engineeringFlow(run: Run | null, readable: boolean): Flow {
  if (!readable)
    return emptyFlow('Readback unavailable. No run state could be read, so nothing is drawn.');
  if (!run) return emptyFlow('No engineering run is saved for this project yet.');

  const runNode: FlowNode = {
    id: 'run',
    title: 'Run',
    kind: 'run',
    state: recordState(run.run.state),
    detail: run.run.state + ' · ' + run.run.phase,
    meta: run.run.model,
    facts: facts(
      ['Run id', run.run.id],
      ['Run state', run.run.state],
      ['Phase', run.run.phase],
      ['Model', run.run.model],
      ['Plan revision', run.run.planRevision],
      ['Plan sha256', run.run.planSha256],
      ['Specification version', run.run.specificationVersion],
      ['Specification sha256', run.run.specificationSha256],
      ['Architecture sha256', run.run.architectureSha256],
      ['Error code', run.run.errorCode],
      ['Created', run.run.createdUtc],
      ['Updated', run.run.updatedUtc],
      ['Tasks recorded', run.tasks.length],
      ['Source files saved', run.files.length],
    ),
  };
  const tasks: FlowNode[] = run.tasks.map((task) => ({
    id: 'task:' + task.id,
    title: clip(task.title),
    kind: 'task',
    state: taskState(task.state),
    detail: task.state,
    meta: '#' + (task.ordinal + 1),
    facts: facts(
      ['Work item id', task.id],
      ['Ordinal', task.ordinal],
      ['Task state', task.state],
      ['Started', task.startedUtc],
      ['Completed', task.completedUtc],
      ['Run id', run.run.id],
      ['Files written', run.files.filter((f) => f.lastWorkItemId === task.id).length],
    ),
  }));
  // A file is joined to the task that last wrote it; the host records that join itself.
  const files: FlowNode[] = run.files.slice(0, 10).map((file) => ({
    id: 'file:' + file.path,
    title: clip(file.path, 34),
    kind: 'artifact',
    state: 'COMPLETE',
    detail: file.purpose,
    meta: short(file.sha256),
    facts: facts(
      ['Path', file.path],
      ['Purpose', file.purpose],
      ['Source sha256', file.sha256],
      ['Written by work item', file.lastWorkItemId],
      ['Updated', file.updatedUtc],
      // The file's contents are not an identifier. They stay on the page, behind the
      // control that already shows saved source.
      ['Characters saved', file.content.length],
    ),
  }));

  const edges: FlowEdge[] = [];
  if (tasks.length) edges.push({ from: 'run', to: tasks[0].id, live: true });
  for (let i = 1; i < tasks.length; i++)
    edges.push({
      from: tasks[i - 1].id,
      to: tasks[i].id,
      label: 'recorded order',
      live: run.tasks[i].state === 'Running',
    });
  for (const file of run.files.slice(0, 10)) {
    const task = run.tasks.find((t) => t.id === file.lastWorkItemId);
    if (task) edges.push({ from: 'task:' + task.id, to: 'file:' + file.path, live: false });
  }

  const columns: FlowColumn[] = [
    { id: 'run', title: 'Run', nodes: [runNode] },
    { id: 'tasks', title: 'Tasks', nodes: tasks },
    { id: 'source', title: 'Written source', nodes: files },
  ];
  // Work returns to the Product Owner, never from one role to another.
  const returned = run.run.state !== 'Running';
  columns.push({
    id: 'return',
    title: 'Returns to',
    nodes: [
      {
        id: 'return:owner',
        title: 'Product Owner',
        kind: 'role',
        state: returned ? 'WAITING' : 'NOT STARTED',
        detail: returned ? 'Holds the result' : 'Waiting for the run to finish',
      },
    ],
  });
  if (files.length)
    edges.push({ from: files[0].id, to: 'return:owner', back: true, live: returned });
  else if (tasks.length)
    edges.push({
      from: tasks[tasks.length - 1].id,
      to: 'return:owner',
      back: true,
      live: returned,
    });

  return { columns, edges, empty: null };
}

/** Quality & Delivery: the source under review, each independent review, what it found,
 * and any repair cycle recorded against it. */
export function qualityFlow(
  reviews: { lead: Review | null; qa: Review | null },
  cycles: readonly Cycle[],
  readable: boolean,
): Flow {
  if (!readable)
    return emptyFlow('Readback unavailable. No review state could be read, so nothing is drawn.');
  const present = [reviews.lead, reviews.qa].filter((r): r is Review => !!r);
  if (!present.length && !cycles.length)
    return emptyFlow('No review is saved for this project yet.');

  const columns: FlowColumn[] = [];
  const edges: FlowEdge[] = [];

  const source = present[0];
  if (source)
    columns.push({
      id: 'source',
      title: 'Under review',
      nodes: [
        {
          id: 'source:node',
          title: 'Generated source',
          kind: 'artifact',
          state: 'COMPLETE',
          detail: 'Bound to one saved run',
          meta: short(source.sourceSha256),
          facts: facts(
            ['Source sha256', source.sourceSha256],
            ['Lineage sha256', source.lineageSha256],
            ['Binding sha256', source.bindingSha256],
            ['Plan sha256', source.planSha256],
            ['Run id', source.runId],
          ),
        },
      ],
    });

  const reviewNodes: FlowNode[] = [];
  for (const [kind, review] of [
    ['lead', reviews.lead],
    ['qa', reviews.qa],
  ] as const) {
    if (!review) continue;
    reviewNodes.push({
      id: 'review:' + kind,
      title: kind === 'lead' ? 'Lead review' : 'QA review',
      kind: 'review',
      state: recordState(review.state),
      detail: review.disposition || review.state,
      meta: review.model,
      facts: facts(
        ['Review id', review.id],
        ['Reviewer', kind === 'lead' ? 'Lead Software Engineer' : 'QA Engineer'],
        ['Review state', review.state],
        ['Disposition', review.disposition],
        ['Current for this source', review.current ? 'Yes' : 'No'],
        ['Model', review.model],
        ['Model digest', review.modelDigest],
        ['Error code', review.errorCode],
        ['Run id', review.runId],
        ['Source sha256', review.sourceSha256],
        ['Binding sha256', review.bindingSha256],
        ['Reports', review.reports.length],
        ['Acceptance criteria', review.criteria.length],
      ),
    });
    if (source)
      edges.push({ from: 'source:node', to: 'review:' + kind, live: review.state === 'Running' });
  }
  if (reviewNodes.length)
    columns.push({ id: 'reviews', title: 'Independent review', nodes: reviewNodes });

  // Findings, counted by severity from the saved reports. Never a score.
  const findings: FlowNode[] = [];
  for (const [kind, review] of [
    ['lead', reviews.lead],
    ['qa', reviews.qa],
  ] as const) {
    if (!review) continue;
    const all = review.reports.flatMap((report) => report.findings);
    if (!all.length) continue;
    const bySeverity = new Map<string, number>();
    for (const finding of all)
      bySeverity.set(finding.severity, (bySeverity.get(finding.severity) ?? 0) + 1);
    const node: FlowNode = {
      id: 'findings:' + kind,
      title: (kind === 'lead' ? 'Lead' : 'QA') + ' findings',
      kind: 'finding',
      state: 'WAITING',
      detail: all.length + ' recorded',
      meta: [...bySeverity].map(([severity, n]) => severity + ' ' + n).join(' · '),
      // Counts and severities only. What a finding says is the review's own wording and
      // belongs on the page, where the owner reads it before classifying it.
      facts: facts(
        ['Review id', review.id],
        ['Findings recorded', all.length],
        ...[...bySeverity].map(([severity, n]) => [severity, n] as const),
        ['Reports', review.reports.length],
        [
          'Criteria with a concern',
          review.criteria.filter((criterion) => criterion.concernCount > 0).length,
        ],
      ),
    };
    findings.push(node);
    edges.push({ from: 'review:' + kind, to: node.id, live: true });
  }
  if (findings.length) columns.push({ id: 'findings', title: 'Findings', nodes: findings });

  const repairs: FlowNode[] = cycles.slice(0, 6).map((cycle) => ({
    id: 'cycle:' + cycle.id,
    title: 'Repair cycle',
    kind: 'repair',
    state: recordState(cycle.jobState),
    detail: cycle.jobState + ' · ' + cycle.runStatus,
    meta: cycle.paths.length + ' file' + (cycle.paths.length === 1 ? '' : 's'),
    facts: facts(
      ['Cycle id', cycle.id],
      ['Job state', cycle.jobState],
      ['Run status', cycle.runStatus],
      ['Phase', cycle.phase],
      ['Current', cycle.current ? 'Yes' : 'No'],
      ['Model', cycle.model],
      ['Error code', cycle.errorCode],
      ['Files in scope', cycle.paths.join(', ')],
      ['Repair run id', cycle.runId],
      ['Parent run id', cycle.parentRunId],
      ['Proposal id', cycle.proposalId],
      ['Owner grant id', cycle.grantId],
      ['Parent source sha256', cycle.parentSourceSha256],
      ['Source sha256', cycle.sourceSha256],
      ['Binding sha256', cycle.bindingSha256],
      ['Created', cycle.createdUtc],
    ),
  }));
  if (repairs.length) {
    columns.push({ id: 'repair', title: 'Owner-approved repair', nodes: repairs });
    // A repair follows the owner's classification of what a review found.
    for (const node of findings) edges.push({ from: node.id, to: repairs[0].id, live: false });
    columns.push({
      id: 'return',
      title: 'Returns to',
      nodes: [
        {
          id: 'return:owner',
          title: 'Product Owner',
          kind: 'role',
          state: 'WAITING',
          detail: 'Classifies and authorises',
        },
      ],
    });
    edges.push({ from: repairs[0].id, to: 'return:owner', back: true, live: true });
  } else if (findings.length) {
    columns.push({
      id: 'return',
      title: 'Returns to',
      nodes: [
        {
          id: 'return:owner',
          title: 'Product Owner',
          kind: 'role',
          state: 'WAITING',
          detail: 'Classifies each finding',
        },
      ],
    });
    for (const node of findings)
      edges.push({ from: node.id, to: 'return:owner', back: true, live: true });
  }

  return { columns, edges, empty: null };
}

/** Team: what the Product Owner has delegated, to whom, and what came back.
 *
 * The hub is a column of its own and every edge has it at one end, so the delegation flow
 * cannot show one role handing work to another. */
export function teamFlow(
  run: Run | null,
  messages: readonly Message[],
  roleModel: (role: string) => string,
  readable: boolean,
): Flow {
  if (!readable)
    return emptyFlow('Readback unavailable. No coordination could be read, so nothing is drawn.');
  const assignments = messages.filter((m) => m.kind === 'TaskAssignment');
  if (!run || !assignments.length)
    return emptyFlow('No coordination round is recorded against the saved run.');

  const hub: FlowNode = {
    id: 'hub',
    title: 'Product Owner',
    kind: 'role',
    state: 'ACTIVE',
    detail:
      assignments.length + ' assignment' + (assignments.length === 1 ? '' : 's') + ' recorded',
    meta: roleModel(hubRole),
    facts: facts(
      ['Role', 'Product Owner'],
      ['Position', 'Sole coordination hub'],
      ['Model', roleModel(hubRole)],
      ['Assignments recorded', assignments.length],
      ['Work items covered', new Set(assignments.map((m) => m.workItemId)).size],
      ['Run id', run.run.id],
    ),
  };
  const columns: FlowColumn[] = [{ id: 'hub', title: 'Hub', nodes: [hub] }];
  const edges: FlowEdge[] = [];

  const assignmentNodes: FlowNode[] = [];
  const roleNodes = new Map<string, FlowNode>();
  // The newest assignment per work item is the one in force.
  const latest = new Map<string, Message>();
  for (const message of assignments) latest.set(message.workItemId, message);

  for (const message of [...latest.values()].slice(0, 8)) {
    const task = run.tasks.find((t) => t.id === message.workItemId);
    const state = task ? taskState(task.state) : 'UNAVAILABLE';
    const node: FlowNode = {
      id: 'assignment:' + message.workItemId,
      title: clip(task?.title ?? 'Assignment', 34),
      kind: 'assignment',
      state,
      detail: task ? task.state : 'No saved task for this message',
      meta: '#' + message.sequence,
      facts: facts(
        ['Message sequence', message.sequence],
        ['Kind', message.kind],
        ['From', message.fromAgent],
        ['To', message.toAgent],
        ['Work item id', message.workItemId],
        ['Task state', task?.state],
        ['Assignment sequence', message.assignmentSequence],
        ['Lease id', message.leaseId],
        ['Message id', message.messageId],
        ['Session id', message.sessionId],
        ['Run id', message.runId],
        ['Plan sha256', message.planSha256],
        ['Source sha256', message.sourceSha256],
        ['Created', message.createdUtc],
      ),
    };
    assignmentNodes.push(node);
    edges.push({ from: 'hub', to: node.id, live: state === 'ACTIVE', label: 'assigns' });

    const roleId = 'role:' + message.toAgent;
    if (!roleNodes.has(roleId))
      roleNodes.set(roleId, {
        id: roleId,
        title: roleDisplayNameOrRaw(message.toAgent),
        kind: 'role',
        state: 'NOT STARTED',
        detail: 'No assignment in force',
        meta: roleModel(message.toAgent),
        facts: facts(
          ['Role', roleDisplayNameOrRaw(message.toAgent)],
          ['Recorded as', message.toAgent],
          ['Model', roleModel(message.toAgent)],
          ['Assigned by', 'Product Owner'],
        ),
      });
    const role = roleNodes.get(roleId)!;
    if (state === 'ACTIVE') {
      role.state = 'ACTIVE';
      role.detail = 'Working now';
    } else if (state === 'COMPLETE' && role.state === 'NOT STARTED') {
      role.state = 'COMPLETE';
      role.detail = 'Returned its work';
    } else if (state === 'BLOCKED') {
      role.state = 'BLOCKED';
      role.detail = 'Needs attention on its page';
    }
    edges.push({ from: node.id, to: roleId, live: state === 'ACTIVE' });
    edges.push({
      from: roleId,
      to: 'hub',
      back: true,
      live: state === 'COMPLETE',
      label: 'returns',
    });
  }

  for (const role of roleNodes.values()) {
    const held = assignmentNodes.filter((node) =>
      edges.some((edge) => edge.from === node.id && edge.to === role.id),
    );
    role.facts = [
      ...(role.facts ?? []),
      ...facts(['Assignments in force', held.length], ['Talks to', 'The Product Owner only']),
    ];
  }
  columns.push({ id: 'assignments', title: 'Assignments', nodes: assignmentNodes });
  columns.push({ id: 'roles', title: 'Roles', nodes: [...roleNodes.values()] });
  return { columns, edges, empty: null };
}

/** History: the saved event ledger as a topology, grouped by who recorded it.
 *
 * An edge is drawn only where an event records an explicit recipient, and only when that
 * recipient is one end of the hub. Nothing is joined by guesswork about time order. */
export function historyFlow(events: readonly Activity[], readable: boolean, limit = 7): Flow {
  if (!readable)
    return emptyFlow('Readback unavailable. No saved events could be read, so nothing is drawn.');
  if (!events.length) return emptyFlow('No saved events for this project yet.');

  const recent = events.slice(-limit);
  const owner: FlowNode[] = [];
  const roles: FlowNode[] = [];
  const host: FlowNode[] = [];
  for (const event of recent) {
    const node: FlowNode = {
      id: 'event:' + event.sequence,
      title: clip(event.label, 38),
      kind: 'event',
      state: event.category === 'Diagnostics' ? 'BLOCKED' : 'COMPLETE',
      detail: event.actor + (event.toActor ? ' → ' + event.toActor : ''),
      meta: '#' + event.sequence + ' · ' + event.category,
      facts: facts(
        ['Sequence', event.sequence],
        ['Kind', event.kind],
        ['Category', event.category],
        ['Actor', event.actor],
        ['Recipient', event.toActor],
        ['Origin', event.origin],
        ['Reference type', event.referenceType],
        ['Reference id', event.referenceId],
        ['Recorded', event.createdUtc],
      ),
    };
    if (event.actor === hubRole) owner.push(node);
    else if (event.actor === 'Host' || event.origin === 'HostObservation') host.push(node);
    else roles.push(node);
  }

  const columns: FlowColumn[] = [
    { id: 'owner', title: 'Product Owner', nodes: owner },
    { id: 'roles', title: 'Roles', nodes: roles },
    { id: 'host', title: 'Host', nodes: host },
  ];
  // A handoff is drawn only between two events that are actually in view.
  const byActor = new Map<string, FlowNode>();
  for (const node of [...owner, ...roles, ...host]) {
    const event = recent.find((e) => 'event:' + e.sequence === node.id)!;
    if (!byActor.has(event.actor)) byActor.set(event.actor, node);
  }
  const edges: FlowEdge[] = [];
  for (const event of recent) {
    if (!event.toActor) continue;
    const to = byActor.get(event.toActor);
    if (!to || to.id === 'event:' + event.sequence) continue;
    edges.push({
      from: 'event:' + event.sequence,
      to: to.id,
      live: false,
      label: 'recorded handoff',
    });
  }
  return { columns, edges, empty: null };
}

/* The readback each of the remaining pages passes in. They are written out here, rather
 * than imported from the pages, so this module names exactly the fields it reads: adding
 * a field to a page's own view cannot quietly widen what the canvas carries. */
export interface OwnerSpecification {
  version: number;
  status: string;
  sha256: string;
  model: string;
  approvedUtc: string | null;
  createdUtc: string;
}
export interface OwnerDecision {
  topic: string;
  status: string;
  effectiveStatus: string;
  revision: number;
  selectedOptionId: string | null;
  recommendedOptionId: string;
  options: readonly unknown[];
  proposalSha256: string;
  specificationVersion: number;
  specificationSha256: string;
  specificationCurrent: boolean;
  proposedUtc: string;
  reviewedUtc: string | null;
}
export interface OwnerPlan {
  revision: number;
  status: string;
  effectiveStatus: string;
  current: boolean;
  model: string;
  planSha256: string;
  architectureSha256: string;
  specificationVersion: number;
  specificationSha256: string;
  approvedUtc: string | null;
  createdUtc: string;
}
export interface KnowledgeSearch {
  querySha256: string;
  model: string;
  modelDigest: string;
  queryLeaseId: string;
  citations: readonly {
    title: string;
    sourceId: string;
    version: number;
    similarity: number;
    offset: number;
    sourceSha256: string;
    indexSha256: string;
    textSha256: string;
    approvalSha256: string;
  }[];
}
export interface CapabilityGrant {
  grantId: string;
  endpoint: string;
  role: string;
  purpose: string;
  model: string;
  modelDigest: string;
  approvalSha256: string;
  schemaSha256: string;
  tool: string;
  state: string;
  revokedUtc: string | null;
  invocationId: string | null;
  invocationSha256: string | null;
  selectionLeaseId: string | null;
  selectionSha256: string | null;
  argumentSha256: string | null;
  resultSha256: string | null;
  continuationLeaseId: string | null;
  continuationSha256: string | null;
}

/** Product Owner: the requirements, the choices made against them, the plan they
 * produced, and the engineering that is waiting on it.
 *
 * What the host wrote in prose — the requirements text, a decision's rationale, an
 * option's wording, the plan's outline — stays on the page. The canvas carries the
 * versions, hashes, statuses and approvals that say which of those things is current. */
export function ownerFlow(
  spec: OwnerSpecification | null,
  decisions: readonly OwnerDecision[],
  plan: OwnerPlan | null,
  readable: boolean,
): Flow {
  if (!readable)
    return emptyFlow(
      'Readback unavailable. No saved requirements could be read, so nothing is drawn.',
    );
  if (!spec) return emptyFlow('No requirements are saved for this project yet.');

  const approved = (at: string | null | undefined) => !!at;
  const specNode: FlowNode = {
    id: 'spec',
    title: 'Requirements',
    kind: 'artifact',
    state: approved(spec.approvedUtc) ? 'COMPLETE' : 'WAITING',
    detail: approved(spec.approvedUtc) ? 'Approved by you' : 'Waiting for your approval',
    meta: 'v' + spec.version,
    facts: facts(
      ['Version', spec.version],
      ['Status', spec.status],
      ['Specification sha256', spec.sha256],
      ['Model', spec.model],
      ['Approved', spec.approvedUtc],
      ['Created', spec.createdUtc],
    ),
  };

  const decisionNodes: FlowNode[] = decisions.slice(0, 6).map((decision) => ({
    id: 'decision:' + decision.topic,
    title: clip(decision.topic, 30),
    kind: 'decision',
    state: decision.selectedOptionId
      ? 'COMPLETE'
      : decision.specificationCurrent
        ? 'WAITING'
        : 'BLOCKED',
    detail: decision.selectedOptionId ? 'You chose an option' : decision.effectiveStatus,
    meta: 'rev ' + decision.revision,
    facts: facts(
      ['Topic', decision.topic],
      ['Status', decision.status],
      ['Effective status', decision.effectiveStatus],
      ['Revision', decision.revision],
      // Which option, not what the option or its rationale said.
      ['Option you chose', decision.selectedOptionId],
      ['Option recommended', decision.recommendedOptionId],
      ['Options offered', decision.options.length],
      ['Proposal sha256', decision.proposalSha256],
      ['Specification version', decision.specificationVersion],
      ['Specification sha256', decision.specificationSha256],
      ['Still matches the requirements', decision.specificationCurrent ? 'Yes' : 'No'],
      ['Proposed', decision.proposedUtc],
      ['Reviewed', decision.reviewedUtc],
    ),
  }));

  const edges: FlowEdge[] = [];
  for (const node of decisionNodes) edges.push({ from: 'spec', to: node.id, live: false });

  const columns: FlowColumn[] = [
    { id: 'requirements', title: 'Requirements', nodes: [specNode] },
    { id: 'choices', title: 'Choices', nodes: decisionNodes },
  ];

  if (plan) {
    const planNode: FlowNode = {
      id: 'plan',
      title: 'Implementation plan',
      kind: 'artifact',
      state: approved(plan.approvedUtc) ? 'COMPLETE' : plan.current ? 'WAITING' : 'BLOCKED',
      detail: approved(plan.approvedUtc)
        ? 'Approved by you'
        : plan.current
          ? plan.effectiveStatus
          : 'Not current for these requirements',
      meta: 'rev ' + plan.revision,
      facts: facts(
        ['Revision', plan.revision],
        ['Status', plan.status],
        ['Effective status', plan.effectiveStatus],
        ['Current', plan.current ? 'Yes' : 'No'],
        ['Model', plan.model],
        ['Plan sha256', plan.planSha256],
        ['Architecture sha256', plan.architectureSha256],
        ['Specification version', plan.specificationVersion],
        ['Specification sha256', plan.specificationSha256],
        ['Approved', plan.approvedUtc],
        ['Created', plan.createdUtc],
      ),
    };
    columns.push({ id: 'plan', title: 'Plan', nodes: [planNode] });
    for (const node of decisionNodes) edges.push({ from: node.id, to: 'plan', live: false });
    if (!decisionNodes.length) edges.push({ from: 'spec', to: 'plan', live: false });
    columns.push({
      id: 'next',
      title: 'Hands over to',
      nodes: [
        {
          id: 'next:engineering',
          title: 'Engineering',
          kind: 'run',
          state: approved(plan.approvedUtc) ? 'WAITING' : 'NOT STARTED',
          detail: approved(plan.approvedUtc)
            ? 'May be started from the Engineering page'
            : 'Waiting for an approved plan',
        },
      ],
    });
    edges.push({ from: 'plan', to: 'next:engineering', live: approved(plan.approvedUtc) });
  }
  return { columns, edges, empty: null };
}

/** Knowledge: what a retrieval actually did.
 *
 * Similarity, offsets and hashes are the host's own record of the search. The retrieved
 * text itself is not: it stays in the citation list on the page, where the owner reads
 * it and can see the source it came from. */
export function knowledgeFlow(search: KnowledgeSearch | null, readable: boolean): Flow {
  if (!readable)
    return emptyFlow(
      'Readback unavailable. No saved retrieval could be read, so nothing is drawn.',
    );
  if (!search)
    return emptyFlow('No retrieval has been run in this session. Search to see what it selected.');

  const query: FlowNode = {
    id: 'query',
    title: 'Query',
    kind: 'event',
    state: 'COMPLETE',
    detail: 'Embedded by a local model',
    meta: short(search.querySha256),
    facts: facts(
      ['Query sha256', search.querySha256],
      ['Embedding model', search.model],
      ['Model digest', search.modelDigest],
      ['Query lease id', search.queryLeaseId],
      ['Citations returned', search.citations.length],
    ),
  };
  const citations: FlowNode[] = search.citations.slice(0, 8).map((citation, index) => ({
    id: 'citation:' + index,
    title: clip(citation.title, 30),
    kind: 'evidence',
    state: 'COMPLETE',
    // A similarity the host measured, reported as the number it is.
    detail: 'similarity ' + citation.similarity.toFixed(4),
    meta: short(citation.sourceSha256),
    facts: facts(
      ['Source title', citation.title],
      ['Source id', citation.sourceId],
      ['Version', citation.version],
      ['Similarity', citation.similarity.toFixed(6)],
      ['Offset in source', citation.offset],
      ['Source sha256', citation.sourceSha256],
      ['Index sha256', citation.indexSha256],
      ['Passage sha256', citation.textSha256],
      ['Approval sha256', citation.approvalSha256],
    ),
  }));
  if (!citations.length)
    return {
      columns: [{ id: 'query', title: 'Retrieval', nodes: [query] }],
      edges: [],
      empty: null,
    };
  return {
    columns: [
      { id: 'query', title: 'Retrieval', nodes: [query] },
      { id: 'citations', title: 'Selected passages', nodes: citations },
    ],
    edges: citations.map((node) => ({ from: 'query', to: node.id, live: false })),
    empty: null,
  };
}

/** Capabilities: each saved grant, and how far it has been taken.
 *
 * A grant is the owner's approval of one tool for one role. The canvas shows the
 * approval, the schema it was approved against and the leases and hashes of anything
 * invoked under it. No argument or result content is carried, only its hash. */
export function capabilityFlow(grants: readonly CapabilityGrant[], readable: boolean): Flow {
  if (!readable)
    return emptyFlow('Readback unavailable. No saved grants could be read, so nothing is drawn.');
  if (!grants.length) return emptyFlow('No capability has been approved for this project yet.');

  const roles = new Map<string, FlowNode>();
  const grantNodes: FlowNode[] = [];
  const invocations: FlowNode[] = [];
  const edges: FlowEdge[] = [];

  for (const grant of grants.slice(0, 8)) {
    const revoked = !!grant.revokedUtc;
    const node: FlowNode = {
      id: 'grant:' + grant.grantId,
      title: clip(grant.tool, 28),
      kind: 'decision',
      state: revoked ? 'BLOCKED' : grant.state === 'Approved' ? 'COMPLETE' : 'WAITING',
      detail: revoked ? 'Revoked by you' : grant.state,
      meta: grant.endpoint,
      facts: facts(
        ['Grant id', grant.grantId],
        ['Tool', grant.tool],
        ['Endpoint', grant.endpoint],
        ['Role', grant.role],
        ['Purpose', grant.purpose],
        ['State', grant.state],
        ['Revoked', grant.revokedUtc],
        ['Model', grant.model],
        ['Model digest', grant.modelDigest],
        ['Approval sha256', grant.approvalSha256],
        ['Schema sha256', grant.schemaSha256],
      ),
    };
    grantNodes.push(node);

    const roleId = 'cap-role:' + grant.role;
    if (!roles.has(roleId))
      roles.set(roleId, {
        id: roleId,
        title: roleDisplayNameOrRaw(grant.role),
        kind: 'role',
        state: 'WAITING',
        detail: 'Approved to use a tool',
        facts: facts(['Role', roleDisplayNameOrRaw(grant.role)], ['Recorded as', grant.role]),
      });
    edges.push({ from: roleId, to: node.id, live: !revoked });

    if (!grant.invocationId) continue;
    const call: FlowNode = {
      id: 'call:' + grant.invocationId,
      title: 'Invocation',
      kind: 'job',
      state: 'COMPLETE',
      detail: 'Recorded against this grant',
      meta: short(grant.resultSha256),
      facts: facts(
        ['Invocation id', grant.invocationId],
        ['Invocation sha256', grant.invocationSha256],
        ['Argument sha256', grant.argumentSha256],
        ['Result sha256', grant.resultSha256],
        ['Selection lease id', grant.selectionLeaseId],
        ['Selection sha256', grant.selectionSha256],
        ['Continuation lease id', grant.continuationLeaseId],
        ['Continuation sha256', grant.continuationSha256],
        ['Under grant', grant.grantId],
      ),
    };
    invocations.push(call);
    edges.push({ from: node.id, to: call.id, live: false });
  }

  const columns: FlowColumn[] = [
    { id: 'roles', title: 'Role', nodes: [...roles.values()] },
    { id: 'grants', title: 'Approved tool', nodes: grantNodes },
  ];
  if (invocations.length)
    columns.push({ id: 'calls', title: 'Recorded invocation', nodes: invocations });
  return { columns, edges, empty: null };
}
