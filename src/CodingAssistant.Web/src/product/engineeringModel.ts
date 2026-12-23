import type { ProductSchemas as S } from './generated/engineering.generated.ts';
import { validId, safeInteger } from './model.ts';
import { record, text, isHash, type Plan } from './planningModel.ts';

export function id(value: unknown): string {
  if (!validId(value)) throw new Error('Invalid saved identifier');
  return value;
}
export function digest(value: unknown): string {
  if (!isHash(value)) throw new Error('Invalid saved digest');
  return value;
}
export function flag(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new Error('Invalid saved flag');
  return value;
}
export function nullable<T>(value: unknown, read: (raw: unknown) => T): T | null {
  return value === null ? null : read(value);
}
export function rows<T>(value: unknown, max: number, read: (raw: unknown) => T): T[] {
  if (!Array.isArray(value) || value.length > max) throw new Error('Invalid saved collection');
  return value.map(read);
}
export function date(value: unknown): string {
  const s = text(value, 100);
  if (!Number.isFinite(Date.parse(s))) throw new Error('Invalid saved date');
  return s;
}
export function distinct(values: readonly string[]) {
  if (new Set(values).size !== values.length) throw new Error('Duplicate saved identity');
}
export function sourcePath(value: unknown): string {
  const s = text(value, 140),
    parts = s.split('/');
  if (
    parts.length > 4 ||
    parts.some(
      (p) =>
        !/^[A-Za-z0-9][A-Za-z0-9_.-]{0,70}$/.test(p) ||
        p.endsWith('.') ||
        ['node_modules', 'bin', 'obj', 'artifacts'].includes(p.toLowerCase()),
    ) ||
    !/\.(cs|csproj|ts|tsx|js|jsx|css|html|json|md|txt|py|sln|yml|yaml)$/i.test(s)
  )
    throw new Error('Invalid saved source path');
  return s;
}
export type Run = {
  run: Omit<S['RunInfo'], 'planRevision' | 'specificationVersion'> & {
    planRevision: number;
    specificationVersion: number;
  };
  tasks: (Omit<S['TaskInfo'], 'ordinal'> & { ordinal: number })[];
  events: (Omit<S['EventInfo'], 'sequence'> & { sequence: number })[];
  files: S['EngineeringSourceFile'][];
};
export function runView(value: unknown, project: string, expectedRun?: string): Run {
  const v = record(value),
    r = record(v.run),
    runId = id(r.id),
    state = text(r.state, 40);
  if (
    r.projectId !== project ||
    (expectedRun !== undefined && runId !== expectedRun) ||
    !['Running', 'Generated', 'Failed', 'Interrupted'].includes(state)
  )
    throw new Error('Invalid run identity/state');
  const run = {
    id: runId,
    projectId: project,
    planRevision: safeInteger(r.planRevision, 1),
    planSha256: digest(r.planSha256),
    specificationVersion: safeInteger(r.specificationVersion, 1),
    specificationSha256: digest(r.specificationSha256),
    architectureSha256: digest(r.architectureSha256),
    model: text(r.model, 200),
    state,
    phase: text(r.phase, 160),
    errorCode: nullable(r.errorCode, (x) => text(x, 120)),
    createdUtc: date(r.createdUtc),
    updatedUtc: date(r.updatedUtc),
  };
  const tasks = rows(v.tasks, 8, (x) => {
    const q = record(x),
      state = text(q.state, 40);
    if (!['Pending', 'Running', 'Completed', 'Failed', 'Interrupted'].includes(state))
      throw new Error('Unknown task state');
    return {
      id: text(q.id, 80),
      ordinal: safeInteger(q.ordinal),
      title: text(q.title, 140),
      state,
      summary: nullable(q.summary, (x) => text(x, 8000)),
      startedUtc: nullable(q.startedUtc, date),
      completedUtc: nullable(q.completedUtc, date),
    };
  });
  distinct(tasks.map((t) => t.id));
  if (tasks.some((t, i) => t.ordinal !== i)) throw new Error('Invalid task ordering');
  const files = rows(v.files, 12, (x) => {
    const f = record(x);
    return {
      path: sourcePath(f.path),
      purpose: text(f.purpose, 2000),
      content: text(f.content, 16001),
      sha256: digest(f.sha256),
      lastWorkItemId: text(f.lastWorkItemId, 80),
      updatedUtc: date(f.updatedUtc),
    };
  });
  distinct(files.map((f) => f.path.toLowerCase()));
  if (
    files.reduce((sum, f) => sum + f.content.length, 0) > 120012 ||
    files.some((f) => !tasks.some((t) => t.id === f.lastWorkItemId))
  )
    throw new Error('Invalid saved file scope');
  const events = rows(v.events, 10000, (x) => {
    const e = record(x);
    return {
      sequence: safeInteger(e.sequence, 1),
      kind: text(e.kind, 120),
      detail: text(e.detail, 8000),
      createdUtc: date(e.createdUtc),
    };
  });
  if (events.some((e, i) => i > 0 && e.sequence <= events[i - 1].sequence))
    throw new Error('Invalid run event order');
  return { run, tasks, files, events };
}
export function latestRun(value: unknown, project: string): Run | null {
  return nullable(record(value).snapshot, (v) => runView(v, project));
}
export type RunDiagnosis = { title: string; summary: string; nextStep: string };
export function runDiagnosis(run: Run): RunDiagnosis | null {
  if (!['Failed', 'Interrupted'].includes(run.run.state)) return null;
  const scopeRejected = run.events.some((event) => /\bWORK_SCOPE\b/.test(event.detail));
  if (scopeRejected)
    return {
      title: 'The response was outside the approved task scope.',
      summary:
        'The Host rejected the adaptive work-scope response before accepting a source change.',
      nextStep:
        'Inspect the saved run and its task scope before deciding whether to resume or return to planning.',
    };
  const messages: Record<string, RunDiagnosis> = {
    MODEL_OUTPUT_REJECTED: {
      title: 'The local model response did not satisfy the source contract.',
      summary: 'No invalid or partial response was promoted to the project source.',
      nextStep:
        'Inspect the saved failure before choosing an explicitly eligible resume or a new plan-bound run.',
    },
    MODEL_OUTPUT_TRUNCATED: {
      title: 'The local model response ended before a complete source result was received.',
      summary:
        'The incomplete response was retained as failure evidence and was not treated as source.',
      nextStep:
        'Inspect the saved run before deciding whether the retained prefix is eligible for resume.',
    },
    MODEL_OUTPUT_ABORTED: {
      title: 'The local model kept repeating itself and Ollama stopped the answer.',
      summary: 'No partial answer was treated as source.',
      nextStep: 'Inspect the saved run before deciding whether an eligible resume exists.',
    },
    MODEL_THINKING_ONLY: {
      title: 'The local model returned no usable source result.',
      summary: 'The Host received reasoning-only output and saved no source from it.',
      nextStep: 'Inspect the saved failure; no automatic retry or execution is implied.',
    },
    STATIC_VALIDATION_FAILED: {
      title: 'The proposed source failed static validation.',
      summary: 'The rejected source was not promoted to the saved project source.',
      nextStep:
        'Inspect the saved validation outcome and the exact approved plan before taking another action.',
    },
    SOURCE_SCOPE_CHANGED: {
      title: 'The source scope no longer matches the approved scope.',
      summary: 'The Host fenced the change because its exact scope binding changed.',
      nextStep:
        'Return to the saved plan and inspect the binding before considering another admission.',
    },
    SOURCE_CHANGED: {
      title: 'The retained source changed after the run was bound.',
      summary:
        'The Host preserved the run but refused to treat the changed source as the same result.',
      nextStep: 'Inspect the exact source and plan bindings before continuing.',
    },
    INFERENCE_QUEUE_TIMEOUT: {
      title: 'The local model did not finish within the available time.',
      summary: 'The run stopped without promoting an unverified or incomplete response.',
      nextStep: 'Inspect the saved run before deciding whether an eligible resume exists.',
    },
    REQUEST_CANCELLED: {
      title: 'The engineering run was stopped.',
      summary: 'The Host fenced late writes and retained the saved work and evidence.',
      nextStep:
        'Inspect the retained prefix before resuming or starting another explicitly approved run.',
    },
  };
  return (
    messages[run.run.errorCode ?? ''] ?? {
      title: `The engineering run ${run.run.state.toLowerCase()}.`,
      summary: run.run.errorCode
        ? `Saved failure category: ${run.run.errorCode}.`
        : 'The Host retained the stopped run without a detailed category.',
      nextStep: 'Inspect the saved outcome before taking another action.',
    }
  );
}
export function boundRun(run: Run | null, plan: Plan | null): boolean {
  return (
    !!run &&
    !!plan &&
    plan.current &&
    plan.status === 'Approved' &&
    run.run.planSha256 === plan.planSha256 &&
    run.run.planRevision === plan.revision &&
    run.run.specificationVersion === plan.specificationVersion &&
    run.run.specificationSha256 === plan.specificationSha256 &&
    run.run.architectureSha256 === plan.architectureSha256
  );
}
export function resumable(run: Run | null, plan: Plan | null): boolean {
  if (
    !run ||
    !boundRun(run, plan) ||
    !['Failed', 'Interrupted'].includes(run.run.state) ||
    /repair/i.test(run.run.phase) ||
    !run.files.length
  )
    return false;
  const prefix = run.tasks.findIndex((t) => t.state !== 'Completed');
  return (
    prefix > 0 &&
    run.tasks.slice(prefix).every((t) => ['Pending', 'Failed', 'Interrupted'].includes(t.state)) &&
    run.files.every((f) => run.tasks.slice(0, prefix).some((t) => t.id === f.lastWorkItemId))
  );
}
export const operations = [
  'SendMessage',
  'ScheduleWork',
  'WriteSource',
  'ReviewCode',
  'ReviewAcceptance',
  'RequestRepair',
] as const;
export type Policy = Omit<S['PolicyView'], 'revision' | 'planRevision' | 'specificationVersion'> & {
  revision: number;
  planRevision: number;
  specificationVersion: number;
};
export function policyView(value: unknown, project: string): Policy {
  const p = record(value),
    ops = rows(p.operations, 6, (v) => text(v, 40)),
    status = text(p.status, 40);
  if (
    p.projectId !== project ||
    !['Proposed', 'Approved', 'Superseded', 'Revoked'].includes(status) ||
    !ops.length ||
    ops.some((o) => !operations.some((k) => k === o))
  )
    throw Error('Invalid delegation policy');
  distinct(ops);
  return {
    projectId: project,
    revision: safeInteger(p.revision, 1),
    planRevision: safeInteger(p.planRevision, 1),
    planSha256: digest(p.planSha256),
    specificationVersion: safeInteger(p.specificationVersion, 1),
    specificationSha256: digest(p.specificationSha256),
    architectureSha256: digest(p.architectureSha256),
    operations: ops,
    policySha256: digest(p.policySha256),
    status,
    createdUtc: date(p.createdUtc),
    approvedUtc: nullable(p.approvedUtc, date),
    current: flag(p.current),
    effectiveStatus: text(p.effectiveStatus, 80),
  };
}
export function policyCurrent(p: Policy | null, plan: Plan | null): boolean {
  return (
    !!p &&
    !!plan &&
    p.current &&
    plan.current &&
    plan.status === 'Approved' &&
    p.planSha256 === plan.planSha256 &&
    p.planRevision === plan.revision &&
    p.specificationSha256 === plan.specificationSha256 &&
    p.specificationVersion === plan.specificationVersion &&
    p.architectureSha256 === plan.architectureSha256
  );
}
export function delegationReview(
  p: Policy,
  verb: 'APPROVE' | 'REVOKE',
): S['ReviewDelegationRequest'] {
  if (
    (verb === 'APPROVE' && (!p.current || p.status !== 'Proposed')) ||
    (verb === 'REVOKE' && !['Approved', 'Proposed'].includes(p.status))
  )
    throw Error('Invalid policy transition');
  return {
    revision: p.revision,
    policySha256: p.policySha256,
    confirmation: verb + ' ' + p.policySha256,
  };
}
const roleNames = [
  'ProductOwner',
  'SolutionArchitect',
  'TechnicalLead',
  'SoftwareEngineer',
  'LeadSoftwareEngineer',
  'QaEngineer',
];
function actor(v: unknown) {
  const s = text(v, 80);
  if (!roleNames.includes(s)) throw Error('Invalid agent');
  return s;
}
export type Message = {
  sequence: number;
  runId: string;
  workItemId: string;
  kind: string;
  fromAgent: string;
  toAgent: string;
  createdUtc: string | null;
  planSha256: string;
  sourceSha256: string;
  summary: string | null;
  leaseId: string | null;
  messageId: string | null;
  assignmentSequence: number | null;
  sessionId: string | null;
};
export function messagePage(value: unknown, project: string, agent: boolean, after = 0): Message[] {
  let cursor = after;
  return rows(record(value).messages, 10000, (v) => {
    const m = record(v),
      sequence = safeInteger(m.sequence, 1),
      kind = text(m.kind, 80);
    if (m.projectId !== project || sequence <= cursor || (agent && m.authorityGranted !== false))
      throw Error('Invalid message binding');
    cursor = sequence;
    return {
      sequence,
      runId: id(m.runId),
      workItemId: text(m.workItemId, 80),
      kind,
      fromAgent: actor(m.fromAgent),
      toAgent: actor(m.toAgent),
      createdUtc: nullable(m.createdUtc, date),
      planSha256: digest(m.planSha256),
      sourceSha256: digest(m.sourceSha256),
      summary: agent ? text(m.summary, 1200) : null,
      leaseId: agent ? nullable(m.leaseId, id) : null,
      messageId: agent ? id(m.messageId) : null,
      assignmentSequence: agent ? safeInteger(m.assignmentSequence, 1) : null,
      sessionId: agent ? nullable(m.sessionId, id) : null,
    };
  });
}
export function matchingAssignment(
  taskId: string,
  run: Run,
  messages: readonly Message[],
): Message | undefined {
  return messages
    .filter(
      (m) =>
        m.kind === 'TaskAssignment' &&
        m.runId === run.run.id &&
        m.planSha256 === run.run.planSha256 &&
        m.workItemId === taskId,
    )
    .at(-1);
}
export function noExecution(value: Record<string, unknown>, keys: readonly string[]) {
  if (keys.some((k) => value[k] !== false))
    throw Error('Unexpected authority or verification state');
}
export type Delivery = Pick<
  S['DeliveryEvidence'],
  | 'projectId'
  | 'runId'
  | 'sourceSha256'
  | 'lineageSha256'
  | 'planSha256'
  | 'architectureSha256'
  | 'specificationSha256'
  | 'currentSource'
  | 'implementationComplete'
> & {
  blockers: string[];
  verification: S['DeliveryVerification'];
  artifacts: S['DeliveryArtifact'][];
  requiredVerification: string[];
  plannedRisks: string[];
};
export function deliveryView(raw: unknown, project: string): Delivery {
  const d = record(raw),
    v = record(d.verification);
  if (d.projectId !== project) throw Error('Wrong delivery project');
  noExecution(d, [
    'executionEnabled',
    'verified',
    'productAccepted',
    'deliveryAllowed',
    'engineeringComplete',
  ]);
  const strings = (value: unknown) => rows(value, 1000, (x) => text(x, 4000));
  const artifacts = rows(d.artifacts, 12, (x) => {
    const a = record(x);
    return { path: sourcePath(a.path), sha256: digest(a.sha256) };
  });
  distinct(artifacts.map((a) => a.path.toLowerCase()));
  return {
    projectId: project,
    runId: nullable(d.runId, id),
    sourceSha256: nullable(d.sourceSha256, digest),
    lineageSha256: nullable(d.lineageSha256, digest),
    planSha256: nullable(d.planSha256, digest),
    architectureSha256: nullable(d.architectureSha256, digest),
    specificationSha256: nullable(d.specificationSha256, digest),
    currentSource: flag(d.currentSource),
    implementationComplete: flag(d.implementationComplete),
    blockers: strings(d.blockers),
    artifacts,
    requiredVerification: strings(d.requiredVerification),
    plannedRisks: strings(d.plannedRisks),
    verification: {
      buildStatus: text(v.buildStatus, 100),
      functionalStatus: text(v.functionalStatus, 100),
      runtimeProfileId: nullable(v.runtimeProfileId, (x) => text(x, 80)),
      runtimeQualificationStatus: text(v.runtimeQualificationStatus, 100),
      stage: text(v.stage, 100),
      staticReviewStatus: text(v.staticReviewStatus, 100),
      mandatoryRuntimeChecks: strings(v.mandatoryRuntimeChecks),
    },
  };
}
export function sameSource(run: Run | null, d: Delivery | null): boolean {
  return (
    !!run &&
    !!d &&
    run.run.id === d.runId &&
    run.run.planSha256 === d.planSha256 &&
    run.run.specificationSha256 === d.specificationSha256 &&
    run.run.architectureSha256 === d.architectureSha256 &&
    run.files.length === d.artifacts.length &&
    run.files.every((f) => d.artifacts.some((a) => a.path === f.path && a.sha256 === f.sha256))
  );
}
