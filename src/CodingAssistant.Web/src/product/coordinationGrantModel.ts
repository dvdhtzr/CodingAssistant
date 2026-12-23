import { validId, safeInteger } from './model.ts';

export type Phase = 'Planning' | 'SourceAndReview';
export const allowed = {
  Planning: [
    'DraftSpecification',
    'RecommendTechnologyStack',
    'RecommendArchitectureStyle',
    'DraftPlan',
  ],
  SourceAndReview: [
    'AdmitInitialSource',
    'LeadReview',
    'QaReview',
    'PrepareLeadRepairProposal',
    'PrepareQaRepairProposal',
  ],
} as const;
export const labels: Record<string, string> = {
  DraftSpecification: 'Write the requirements',
  RecommendTechnologyStack: 'Recommend the technology',
  RecommendArchitectureStyle: 'Recommend the structure',
  DraftPlan: 'Write the plan',
  AdmitInitialSource: 'Write the code',
  LeadReview: 'Lead review',
  QaReview: 'QA review',
  PrepareLeadRepairProposal: 'Prepare a repair proposal from the Lead review',
  PrepareQaRepairProposal: 'Prepare a repair proposal from the QA review',
};
export const roles: Record<string, string> = {
  DraftSpecification: 'Product Owner',
  RecommendTechnologyStack: 'Solution Architect',
  RecommendArchitectureStyle: 'Solution Architect',
  DraftPlan: 'Technical Lead',
  AdmitInitialSource: 'Software Engineer',
  LeadReview: 'Lead Software Engineer',
  QaReview: 'QA Engineer',
  PrepareLeadRepairProposal: 'Technical Lead',
  PrepareQaRepairProposal: 'Technical Lead',
};
const phaseRoles = {
  Planning: ['ProductOwner', 'SolutionArchitect', 'TechnicalLead'],
  SourceAndReview: ['SoftwareEngineer', 'LeadSoftwareEngineer', 'QaEngineer'],
};
const states = ['Proposed', 'Approved', 'Completed', 'Revoked', 'Expired', 'Interrupted'];
const intentStates = ['Reserved', 'Succeeded', 'Failed', 'Interrupted', 'Cancelled'];
const jobStates = [
  'Queued',
  'Admitted',
  'Running',
  'Succeeded',
  'Failed',
  'Interrupted',
  'Cancelled',
];
const stopReasons = [
  'Completed',
  'OwnerStopped',
  'Expired',
  'HostRestart',
  'ScopeChanged',
  'ModelChanged',
  'ConflictingOperation',
  'FailedPredecessor',
  'UncertainOutcome',
  'BudgetExhausted',
  'NeedsOwnerAuthority',
];
const obj = (v: unknown): Record<string, unknown> => {
  if (!v || typeof v !== 'object' || Array.isArray(v)) throw Error('Invalid coordination object');
  return v as Record<string, unknown>;
};
const text = (v: unknown): string => {
  if (typeof v !== 'string' || !v.length || v.length > 512)
    throw Error('Invalid coordination text');
  return v;
};
const hash = (v: unknown): string => {
  const s = text(v);
  if (!/^[a-f0-9]{64}$/.test(s)) throw Error('Invalid coordination hash');
  return s;
};
const id = (v: unknown): string => {
  if (!validId(v)) throw Error('Invalid coordination identifier');
  return v;
};
const one = (v: unknown, choices: readonly string[]) => {
  const s = text(v);
  if (!choices.includes(s)) throw Error('Invalid coordination state');
  return s;
};
const maybe = <T>(v: unknown, read: (x: unknown) => T): T | null =>
  v === null || v === undefined ? null : read(v);
const bool = (v: unknown): boolean => {
  if (typeof v !== 'boolean') throw Error('Invalid coordination boolean');
  return v;
};
const no = (v: unknown) => {
  if (v !== false) throw Error('Unexpected coordination authority');
  return false as const;
};
const date = (v: unknown) => {
  const s = text(v);
  if (!Number.isFinite(Date.parse(s))) throw Error('Invalid coordination date');
  return s;
};
const arr = (v: unknown, max: number) => {
  if (!Array.isArray(v) || v.length > max) throw Error('Invalid coordination array');
  return v as unknown[];
};
const artifact = (v: unknown) => {
  const a = obj(v);
  return { revision: safeInteger(a.revision, 1), sha256: hash(a.sha256) };
};
const choice = (v: unknown) => {
  const a = obj(v);
  return {
    revision: safeInteger(a.revision, 1),
    proposalSha256: hash(a.proposalSha256),
    selectedOptionId: text(a.selectedOptionId),
  };
};

export function coordinationGrant(
  raw: unknown,
  project: string,
  expectedPhase: string,
  expectedId?: string,
) {
  const g = obj(raw),
    phase = one(g.phase, ['Planning', 'SourceAndReview']) as Phase,
    grantId = id(g.grantId);
  if (
    id(g.projectId) !== project ||
    phase !== expectedPhase ||
    (expectedId && expectedId !== grantId)
  )
    throw Error('Wrong coordination scope');
  const ops = arr(g.allowedOperations, 5).map((v) => one(v, allowed[phase]));
  if (ops.join('|') !== allowed[phase].join('|')) throw Error('Unexpected operation budget');
  const models = arr(g.models, 3).map((v) => {
    const m = obj(v);
    return { role: one(m.role, phaseRoles[phase]), name: text(m.name), digest: hash(m.digest) };
  });
  if (models.map((m) => m.role).join('|') !== phaseRoles[phase].join('|'))
    throw Error('Unexpected model roster');
  const b = obj(g.baseline);
  const baseline = {
    projectRevision: safeInteger(b.projectRevision, 1),
    objectiveSha256: hash(b.objectiveSha256),
    interviewSequence: safeInteger(b.interviewSequence),
    specification: maybe(b.specification, artifact),
    technologyRevision: safeInteger(b.technologyRevision),
    architectureRevision: safeInteger(b.architectureRevision),
    technologyChoice: maybe(b.technologyChoice, choice),
    architectureChoice: maybe(b.architectureChoice, choice),
    architectureSha256: maybe(b.architectureSha256, hash),
    plan: maybe(b.plan, artifact),
    runId: maybe(b.runId, id),
    technologyProposalSha256: maybe(b.technologyProposalSha256, hash),
    architectureProposalSha256: maybe(b.architectureProposalSha256, hash),
  };
  if (
    phase === 'SourceAndReview' &&
    (!baseline.plan ||
      !baseline.specification ||
      !baseline.architectureSha256 ||
      !baseline.technologyChoice ||
      !baseline.architectureChoice)
  )
    throw Error('Missing source binding');
  const operations = arr(g.operations, ops.length).map((v) => {
    const o = obj(v);
    const state = one(o.state, intentStates),
      jobState = maybe(o.jobState, (v) => one(v, jobStates)),
      attempt = maybe(o.attempt, (v) => safeInteger(v));
    const resultSha256 = maybe(o.resultSha256, hash),
      durableSuccessPair = bool(o.durableSuccessPair),
      receiptPresent = bool(o.receiptPresent);
    if (
      (state === 'Succeeded') !== !!resultSha256 ||
      (durableSuccessPair &&
        (state !== 'Succeeded' || jobState !== 'Succeeded' || attempt !== 1)) ||
      (receiptPresent && state !== 'Succeeded')
    )
      throw Error('Inconsistent coordination receipt');
    return {
      id: id(o.id),
      jobId: id(o.jobId),
      operation: one(o.operation, ops),
      state,
      stopReason: maybe(o.stopReason, (v) => one(v, stopReasons)),
      resultSha256,
      jobState,
      attempt,
      jobBindingSha256: maybe(o.jobBindingSha256, hash),
      durableSuccessPair,
      receiptPresent,
    };
  });
  if (
    new Set(operations.map((o) => o.operation)).size !== operations.length ||
    new Set(operations.map((o) => o.jobId)).size !== operations.length ||
    new Set(operations.map((o) => o.id)).size !== operations.length
  )
    throw Error('Duplicate coordination identity');
  const state = one(g.state, states),
    createdUtc = date(g.createdUtc),
    expiresUtc = date(g.expiresUtc),
    stopReason = maybe(g.stopReason, (v) => one(v, stopReasons));
  if (
    Date.parse(expiresUtc) <= Date.parse(createdUtc) ||
    Date.parse(expiresUtc) - Date.parse(createdUtc) > 86400000 ||
    ['Proposed', 'Approved'].includes(state) !== (stopReason === null)
  )
    throw Error('Invalid coordination lifecycle');
  return {
    projectId: project,
    grantId,
    revision: safeInteger(g.revision, 1),
    phase,
    bindingSha256: hash(g.bindingSha256),
    state,
    stopReason,
    createdUtc,
    expiresUtc,
    baseline,
    allowedOperations: ops,
    models,
    operations,
    mayReplay: no(g.mayReplay),
    executionEnabled: no(g.executionEnabled),
    sourceWriteAuthorized: no(g.sourceWriteAuthorized),
  };
}
export type Grant = ReturnType<typeof coordinationGrant>;
export function coordinationStatus(raw: unknown, project: string) {
  const s = obj(raw);
  if (id(s.projectId) !== project) throw Error('Wrong coordination project');
  const planning = maybe(s.planning, (v) => coordinationGrant(v, project, 'Planning'));
  const source = maybe(s.source, (v) => coordinationGrant(v, project, 'SourceAndReview'));
  if (
    planning &&
    source &&
    ['Proposed', 'Approved'].includes(planning.state) &&
    ['Proposed', 'Approved'].includes(source.state)
  )
    throw Error('Conflicting grants');
  return { projectId: project, planning, source, executionEnabled: no(s.executionEnabled) };
}
export type CoordinationStatus = ReturnType<typeof coordinationStatus>;
export function sourcePreview(raw: unknown, project: string, grantId: string) {
  const p = obj(raw);
  if (id(p.projectId) !== project || id(p.grantId) !== grantId) throw Error('Wrong source preview');
  const admissionSha256 = hash(p.admissionSha256),
    confirmation = text(p.confirmation);
  if (confirmation !== 'ADMIT COORDINATED SOURCE ' + admissionSha256)
    throw Error('Invalid source confirmation');
  return {
    projectId: project,
    grantId,
    revision: safeInteger(p.revision, 1),
    bindingSha256: hash(p.bindingSha256),
    planRevision: safeInteger(p.planRevision, 1),
    planSha256: hash(p.planSha256),
    admissionSha256,
    confirmation,
  };
}
export type SourcePreview = ReturnType<typeof sourcePreview>;
export function sourceAdmission(raw: unknown, project: string, grantId: string) {
  const s = obj(raw);
  if (id(s.projectId) !== project || id(s.grantId) !== grantId)
    throw Error('Wrong source admission');
  return {
    projectId: project,
    grantId,
    runId: id(s.runId),
    jobId: id(s.jobId),
    created: bool(s.created),
    executionEnabled: no(s.executionEnabled),
  };
}
export function sameGrant(a: Grant, b: Grant) {
  return (
    a.projectId === b.projectId &&
    a.phase === b.phase &&
    a.grantId === b.grantId &&
    a.revision === b.revision &&
    a.bindingSha256 === b.bindingSha256
  );
}
export function activeGrant(s: CoordinationStatus | null) {
  return (
    [s?.source, s?.planning].find((g) => g && ['Proposed', 'Approved'].includes(g.state)) ?? null
  );
}
export function matchingSourcePreview(g: Grant, p: SourcePreview | null) {
  return (
    !!p &&
    g.phase === 'SourceAndReview' &&
    g.state === 'Approved' &&
    g.operations.length === 0 &&
    p.projectId === g.projectId &&
    p.grantId === g.grantId &&
    p.revision === g.revision &&
    p.bindingSha256 === g.bindingSha256 &&
    p.planRevision === g.baseline.plan?.revision &&
    p.planSha256 === g.baseline.plan?.sha256
  );
}
export function coordinationDecision(g: Grant, verb: 'APPROVE' | 'REVOKE') {
  return {
    phase: g.phase,
    grantId: g.grantId,
    revision: g.revision,
    bindingSha256: g.bindingSha256,
    confirmation: verb + ' COORDINATION ' + g.bindingSha256,
  };
}
