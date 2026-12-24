import {
  emptyFlow,
  taskState,
  type Flow,
  type FlowColumn,
  type FlowEdge,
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
  };
  const tasks: FlowNode[] = run.tasks.map((task) => ({
    id: 'task:' + task.id,
    title: clip(task.title),
    kind: 'task',
    state: taskState(task.state),
    detail: task.state,
    meta: '#' + (task.ordinal + 1),
  }));
  // A file is joined to the task that last wrote it; the host records that join itself.
  const files: FlowNode[] = run.files.slice(0, 10).map((file) => ({
    id: 'file:' + file.path,
    title: clip(file.path, 34),
    kind: 'artifact',
    state: 'COMPLETE',
    detail: file.purpose,
    meta: short(file.sha256),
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
