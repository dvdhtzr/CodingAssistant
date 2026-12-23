export const roles = [
  ['ProductOwner', 'Product Owner'],
  ['SolutionArchitect', 'Solution Architect'],
  ['TechnicalLead', 'Technical Lead'],
  ['SoftwareEngineer', 'Software Engineer'],
  ['LeadSoftwareEngineer', 'Lead Software Engineer'],
  ['QaEngineer', 'QA Engineer'],
] as const;

export interface Project {
  id: string;
  title: string;
}
export interface RoleModel {
  role: string;
  model: string;
  source: string;
  overridden: boolean;
}
export interface ActivityEvent {
  sequence: number;
  kind: string;
  category: string;
  label: string;
  origin: string;
  actor: string;
  toActor: string | null;
  referenceType: string | null;
  referenceId: string | null;
  referenceSequence: number | null;
  sourceSha256: string | null;
  model: string | null;
  payload: unknown;
  createdUtc: string;
}
export interface Lease {
  id: string;
  role: string;
  referenceId: string;
  model: string;
  state: string;
  startedUtc: string;
  finishedUtc: string | null;
  sourceSha256?: string | null;
  modelDigest?: string | null;
  responseSha256?: string | null;
  referenceSha256?: string;
}
export interface ActivityPage {
  events: ActivityEvent[];
  nextAfter: number;
}
export interface Feed {
  events: ActivityEvent[];
  cursor: number;
  evicted: number;
}
export interface Filters {
  role: string;
  category: string;
  search: string;
  run: string;
}

export const pageSize = 200;
export const retainedLimit = 10_000;
export const emptyFeed = (): Feed => ({ events: [], cursor: 0, evicted: 0 });

export function appendPage(feed: Feed, page: ActivityPage, limit = retainedLimit): Feed {
  let cursor = feed.cursor;
  if (!Array.isArray(page.events) || page.events.length > pageSize)
    throw new Error('Invalid activity page');
  for (const event of page.events) {
    if (!Number.isSafeInteger(event.sequence) || event.sequence <= cursor)
      throw new Error('Invalid activity order');
    cursor = event.sequence;
  }
  if (page.nextAfter !== cursor) throw new Error('Invalid activity cursor');
  if (!page.events.length) return feed;
  const combined = [...feed.events, ...page.events];
  const evicted = Math.max(0, combined.length - limit);
  return { events: combined.slice(evicted), cursor, evicted: feed.evicted + evicted };
}

const engineeringReference =
  /^engineering:([a-f0-9]{32}):(?:[a-zA-Z0-9_-]{1,48}|repair:[a-f0-9]{32}(?::[1-3])?|recheck:[a-f0-9]{32}:(?:LeadSoftwareEngineer|QaEngineer)(?::[a-f0-9]{64})?)$/;
const runId = /^[a-f0-9]{32}$/;
const traceStages = new Set([
  'InvocationStarted',
  'RoundStarted',
  'LeaseLinked',
  'ProviderObserved',
  'TransportReturned',
  'TransportRejected',
  'ValidationRejected',
  'CorrectionAppended',
  'ConsultationAppended',
  'CandidateAccepted',
  'InvocationStopped',
  'InvocationCancelled',
]);
export interface OperationalTraceDetail {
  stage: string;
  round: number;
  attempt: number;
  leaseId: string | null;
  hostMessageCount: number | null;
}
export interface ObservedOperation {
  id: string;
  path: 'Pipeline' | 'DirectRound';
  purpose: string;
  referenceSha256: string;
  knowledgeContextSha256: string | null;
  jobId?: string;
  policySha256?: string;
  maxAttempts?: number;
  maxConsultations?: number;
}

// Fixed host operation vocabulary. A label never conveys admission or review authority.
const operationIdentities: Record<string, readonly [string, string, string, ...string[]]> = {
  ProductOwnerInterview: ['Pipeline', 'Interview', 'ProductOwner'],
  ProductOwnerSpecification: ['Pipeline', 'Specification', 'ProductOwner'],
  ProductOwnerKnowledgeSpecification: ['DirectRound', 'Specification', 'ProductOwner'],
  SolutionArchitectRecommendation: ['Pipeline', 'Architecture', 'SolutionArchitect'],
  SolutionArchitectKnowledgeRecommendation: ['DirectRound', 'Architecture', 'SolutionArchitect'],
  TechnicalLeadPlan: ['Pipeline', 'TechnicalLead', 'TechnicalLead'],
  TechnicalLeadKnowledgePlan: ['DirectRound', 'TechnicalLead', 'TechnicalLead'],
  TechnicalLeadCommunication: ['Pipeline', 'TechnicalLead', 'TechnicalLead'],
  TechnicalLeadReorganization: ['Pipeline', 'TechnicalLead', 'TechnicalLead'],
  TechnicalLeadDelegatedTriage: ['Pipeline', 'TechnicalLead', 'TechnicalLead'],
  SoftwareEngineerImplementation: ['Pipeline', 'SoftwareEngineer', 'SoftwareEngineer'],
  SoftwareEngineerRepair: ['Pipeline', 'SoftwareEngineer', 'SoftwareEngineer'],
  DraftManifest: ['Pipeline', 'DraftPlan', 'SoftwareEngineer'],
  DraftFile: ['Pipeline', 'DraftFile', 'SoftwareEngineer'],
  HtmlPreview: ['Pipeline', 'HtmlPreview', 'SoftwareEngineer'],
  McpFixtureSelection: ['DirectRound', 'McpFixtureSelection', 'SoftwareEngineer'],
  McpFixtureContinuation: ['DirectRound', 'McpFixtureContinuation', 'SoftwareEngineer'],
  LeadFileReview: ['Pipeline', 'LeadSoftwareEngineer', 'LeadSoftwareEngineer'],
  QaFileReview: ['Pipeline', 'QaEngineer', 'QaEngineer'],
  BehavioralContractReview: ['DirectRound', 'BehavioralContractReview', 'QaEngineer'],
};
// Saved activity from before these two operations gained validated retries used a single direct round.
const formerlyDirect = new Set(['TechnicalLeadCommunication', 'TechnicalLeadDelegatedTriage']);
export function observedOperation(event: ActivityEvent): ObservedOperation | null {
  if (
    event.kind !== 'ObservatoryInvocationObserved' ||
    event.referenceType !== 'ObservatoryInvocation' ||
    event.origin !== 'HostObservation' ||
    !runId.test(event.referenceId ?? '') ||
    !event.payload ||
    typeof event.payload !== 'object'
  )
    return null;
  const raw = (event.payload as Record<string, unknown>).operation;
  if (!raw || typeof raw !== 'object') return null;
  const v = raw as Record<string, unknown>;
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  if (
    typeof v.id !== 'string' ||
    (v.path !== 'Pipeline' && v.path !== 'DirectRound') ||
    typeof v.purpose !== 'string' ||
    !hash(v.referenceSha256) ||
    !(v.knowledgeContextSha256 === null || hash(v.knowledgeContextSha256))
  )
    return null;
  const reviewer =
    (event.actor === 'LeadSoftwareEngineer' || event.actor === 'QaEngineer') &&
    v.purpose === event.actor;
  const valid =
    v.id === 'RepairRecheck'
      ? reviewer && v.path === 'Pipeline'
      : v.id === 'LineageRecheck' || v.id === 'IssueVerification'
        ? reviewer && v.path === 'DirectRound'
        : v.id === 'Unclassified'
          ? roles.some(([role]) => role === event.actor) &&
            [
              'Interview',
              'Specification',
              'Architecture',
              'TechnicalLead',
              'SoftwareEngineer',
              'QaEngineer',
              'LeadSoftwareEngineer',
              'DraftPlan',
              'DraftFile',
              'HtmlPreview',
              'BehavioralContractReview',
              'CausalEvidenceSelection',
              'McpFixtureSelection',
              'McpFixtureContinuation',
            ].includes(v.purpose)
          : Object.hasOwn(operationIdentities, v.id) &&
            (operationIdentities[v.id][0] === v.path ||
              (v.path === 'DirectRound' && formerlyDirect.has(v.id))) &&
            operationIdentities[v.id][1] === v.purpose &&
            operationIdentities[v.id].slice(2).includes(event.actor);
  if (
    !valid ||
    (v.jobId !== undefined &&
      (!['LineageRecheck', 'RepairRecheck'].includes(v.id) ||
        typeof v.jobId !== 'string' ||
        !runId.test(v.jobId)))
  )
    return null;
  const bounded = (n: unknown): n is number =>
    typeof n === 'number' && Number.isInteger(n) && n >= 0 && n <= 100;
  if (v.policySha256 !== undefined && !hash(v.policySha256)) return null;
  if (
    (v.maxAttempts !== undefined || v.maxConsultations !== undefined) &&
    (v.path !== 'Pipeline' || !bounded(v.maxAttempts) || !bounded(v.maxConsultations))
  )
    return null;
  return {
    id: v.id,
    path: v.path,
    purpose: v.purpose,
    referenceSha256: v.referenceSha256,
    knowledgeContextSha256: v.knowledgeContextSha256,
    ...(typeof v.jobId === 'string' ? { jobId: v.jobId } : {}),
    ...(hash(v.policySha256) ? { policySha256: v.policySha256 } : {}),
    ...(bounded(v.maxAttempts) && bounded(v.maxConsultations)
      ? { maxAttempts: v.maxAttempts, maxConsultations: v.maxConsultations }
      : {}),
  };
}

export function operationalTrace(event: ActivityEvent): OperationalTraceDetail | null {
  if (
    event.kind !== 'ObservatoryInvocationObserved' ||
    event.referenceType !== 'ObservatoryInvocation' ||
    event.origin !== 'HostObservation' ||
    !runId.test(event.referenceId ?? '') ||
    !event.payload ||
    typeof event.payload !== 'object'
  )
    return null;
  const p = event.payload as Record<string, unknown>;
  // Historical AO2/AO3 events are SE-only. AO4 rows must carry a valid role/operation identity.
  const operation = observedOperation(event);
  if (p.operation !== undefined ? !operation : event.actor !== 'SoftwareEngineer') return null;
  if (
    operation?.path === 'DirectRound' &&
    typeof p.stage === 'string' &&
    ![
      'InvocationStarted',
      'RoundStarted',
      'LeaseLinked',
      'ProviderObserved',
      'TransportReturned',
      'InvocationStopped',
      'InvocationCancelled',
    ].includes(p.stage)
  )
    return null;
  const count = (v: unknown): v is number =>
    typeof v === 'number' && Number.isSafeInteger(v) && v >= 0;
  if (
    p.schemaVersion !== 1 ||
    typeof p.stage !== 'string' ||
    !traceStages.has(p.stage) ||
    !count(p.round) ||
    !count(p.attempt) ||
    !(p.leaseId === null || (typeof p.leaseId === 'string' && runId.test(p.leaseId))) ||
    !(p.hostMessageCount === null || count(p.hostMessageCount))
  )
    return null;
  return {
    stage: p.stage,
    round: p.round,
    attempt: p.attempt,
    leaseId: p.leaseId,
    hostMessageCount: p.hostMessageCount,
  };
}
export interface KnowledgeSaveEvidence {
  sequence: number;
  leaseId: string;
  artifactType: string;
  artifactSha256: string;
  contextSha256: string;
  modelDigest: string;
  responseSha256: string;
  citationCount: number;
}

// Join only an exact observed round to its existing atomically committed knowledge receipt.
// A matching historical save does not assert semantic reliance, current approval, or verification.
export function knowledgeSaveEvidence(
  observation: ActivityEvent,
  lease: Lease | undefined,
  events: readonly ActivityEvent[],
): KnowledgeSaveEvidence | null {
  const trace = operationalTrace(observation);
  const operation = observedOperation(observation);
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  if (
    !trace ||
    trace.stage !== 'LeaseLinked' ||
    !operation?.knowledgeContextSha256 ||
    !lease ||
    trace.leaseId !== lease.id ||
    lease.role !== observation.actor ||
    lease.model !== observation.model ||
    (lease.referenceSha256 !== undefined && lease.referenceSha256 !== operation.referenceSha256) ||
    lease.sourceSha256 !== observation.sourceSha256 ||
    lease.state !== 'ResponseAccepted' ||
    !hash(lease.modelDigest) ||
    !hash(lease.responseSha256)
  )
    return null;
  const matches = events.filter(
    (e) =>
      e.origin === 'HostObservation' &&
      ['RoleKnowledgeContextUsed', 'KnowledgeArchitectureContextUsed'].includes(e.kind) &&
      e.actor === observation.actor &&
      e.model === observation.model &&
      e.sourceSha256 === operation.knowledgeContextSha256 &&
      e.sequence > observation.sequence &&
      e.payload &&
      typeof e.payload === 'object' &&
      (e.payload as Record<string, unknown>).LeaseId === lease.id,
  );
  if (matches.length !== 1) return null;
  const row = matches[0];
  const p = row.payload as Record<string, unknown>;
  if (
    !row.referenceType ||
    !hash(row.referenceId) ||
    p.ModelDigest !== lease.modelDigest ||
    p.ResponseSha256 !== lease.responseSha256 ||
    typeof p.count !== 'number' ||
    !Number.isSafeInteger(p.count) ||
    p.count < 1 ||
    p.count > 8
  )
    return null;
  return {
    sequence: row.sequence,
    leaseId: lease.id,
    artifactType: row.referenceType,
    artifactSha256: row.referenceId,
    contextSha256: operation.knowledgeContextSha256,
    modelDigest: lease.modelDigest,
    responseSha256: lease.responseSha256,
    citationCount: p.count,
  };
}

export interface RoleArtifactEvidence {
  sequence: number;
  kind: string;
  artifactId: string;
  referenceType: string;
  responseSha256: string;
  modelDigest: string;
  toActor: string | null;
}

// Existing transactionally published evidence only. An agent proposal remains a proposal;
// an independent file assessment is static, and neither grants execution or review closure.
export function roleArtifactEvidence(
  observation: ActivityEvent,
  lease: Lease | undefined,
  events: readonly ActivityEvent[],
): RoleArtifactEvidence | null {
  const trace = operationalTrace(observation);
  const operation = observedOperation(observation);
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  if (
    !trace ||
    trace.stage !== 'LeaseLinked' ||
    !operation ||
    !lease ||
    lease.id !== trace.leaseId ||
    lease.role !== observation.actor ||
    lease.model !== observation.model ||
    (lease.referenceSha256 !== undefined && lease.referenceSha256 !== operation.referenceSha256) ||
    lease.sourceSha256 !== observation.sourceSha256 ||
    lease.state !== 'ResponseAccepted' ||
    !hash(lease.responseSha256) ||
    !hash(lease.modelDigest)
  )
    return null;
  const allowed = (e: ActivityEvent) => {
    switch (operation.id) {
      case 'TechnicalLeadCommunication':
        return (
          e.referenceType === 'AgentCommunication' &&
          e.origin === 'AgentProposal' &&
          [
            'ClarificationRequested',
            'ClarificationProvided',
            'Recommendation',
            'BlockerRaised',
            'ReviewRequested',
            'RepairRequested',
            'CompletionRequested',
          ].includes(e.kind)
        );
      case 'TechnicalLeadDelegatedTriage':
        return (
          e.referenceType === 'RepairProposal' &&
          e.origin === 'AgentProposal' &&
          e.kind === 'RepairFindingClassified'
        );
      case 'LeadFileReview':
        return (
          e.referenceType === 'LeadReview' &&
          e.origin === 'HostObservation' &&
          e.kind === 'LeadFileReviewed'
        );
      case 'QaFileReview':
        return (
          e.referenceType === 'QaReview' &&
          e.origin === 'HostObservation' &&
          e.kind === 'QaFileReviewed'
        );
      case 'BehavioralContractReview':
        return (
          e.referenceType === 'BehavioralContractReview' &&
          e.origin === 'HostObservation' &&
          e.kind === 'BehavioralCriterionReviewed'
        );
      case 'IssueVerification':
        return (
          e.referenceType === 'IssueVerification' &&
          e.origin === 'HostObservation' &&
          e.kind === 'IssueStaticRecheckRecorded'
        );
      default:
        return false;
    }
  };
  const matches = events
    .filter(
      (e) =>
        allowed(e) &&
        e.actor === observation.actor &&
        e.model === observation.model &&
        e.sourceSha256 === observation.sourceSha256 &&
        e.sequence > observation.sequence &&
        e.payload &&
        typeof e.payload === 'object',
    )
    .filter((e) => {
      const p = e.payload as Record<string, unknown>;
      if (operation.id === 'BehavioralContractReview' || operation.id === 'IssueVerification') {
        const receipt = p.receipt as Record<string, unknown> | undefined;
        return (
          receipt?.leaseId === lease.id &&
          receipt.responseSha256 === lease.responseSha256 &&
          hash(p.receiptSha256)
        );
      }
      return (
        p.leaseId === lease.id &&
        p.ModelDigest === lease.modelDigest &&
        p.ResponseSha256 === lease.responseSha256
      );
    });
  if (matches.length !== 1) return null;
  const row = matches[0];
  if (!row.referenceType || !runId.test(row.referenceId ?? '')) return null;
  return {
    sequence: row.sequence,
    kind: row.kind,
    artifactId: row.referenceId!,
    referenceType: row.referenceType,
    responseSha256: lease.responseSha256,
    modelDigest: lease.modelDigest,
    toActor: row.toActor,
  };
}

export interface WorkBinding {
  runId: string;
  workItemId: string;
  jobId: string;
}
export function observedWorkBinding(event: ActivityEvent): WorkBinding | null {
  if (event.actor !== 'SoftwareEngineer' || !operationalTrace(event)) return null;
  const raw = (event.payload as Record<string, unknown>).workBinding;
  if (!raw || typeof raw !== 'object') return null;
  const value = raw as Record<string, unknown>;
  if (
    typeof value.runId !== 'string' ||
    !runId.test(value.runId) ||
    typeof value.jobId !== 'string' ||
    !runId.test(value.jobId) ||
    typeof value.workItemId !== 'string' ||
    value.workItemId.length < 2 ||
    value.workItemId.length > 48 ||
    !/^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/.test(value.workItemId)
  )
    return null;
  return { runId: value.runId, workItemId: value.workItemId, jobId: value.jobId };
}
export function workReference(binding: WorkBinding): string {
  return 'engineering:' + binding.runId + ':' + binding.workItemId;
}
export function leaseRun(lease: Lease): string | null {
  return engineeringReference.exec(lease.referenceId)?.[1] ?? null;
}
export function eventRun(event: ActivityEvent, leases: ReadonlyMap<string, Lease>): string | null {
  const binding = observedWorkBinding(event);
  if (binding) {
    const trace = operationalTrace(event)!;
    const lease = trace.leaseId ? leases.get(trace.leaseId) : undefined;
    return lease &&
      (lease.role !== 'SoftwareEngineer' || lease.referenceId !== workReference(binding))
      ? null
      : binding.runId;
  }
  const trace = operationalTrace(event);
  if (trace?.leaseId) {
    const lease = leases.get(trace.leaseId);
    const operation = observedOperation(event);
    if (
      lease &&
      lease.role === event.actor &&
      lease.model === event.model &&
      (lease.sourceSha256 === undefined || lease.sourceSha256 === event.sourceSha256) &&
      (!operation || lease.referenceSha256 === operation.referenceSha256)
    )
      return leaseRun(lease);
  }
  const reference = event.referenceId ?? '';
  if (
    ['EngineeringRun', 'EngineeringMessage'].includes(event.referenceType ?? '') &&
    runId.test(reference)
  )
    return reference;
  if (event.referenceType === 'OllamaQueue')
    return engineeringReference.exec(reference)?.[1] ?? null;
  if (event.referenceType === 'OllamaRequest') {
    const lease = leases.get(reference);
    return lease ? leaseRun(lease) : null;
  }
  return null;
}
export function visibleEvents(
  events: readonly ActivityEvent[],
  filters: Filters,
  leases: ReadonlyMap<string, Lease>,
) {
  const search = filters.search.trim().toLowerCase();
  return events.filter(
    (event) =>
      (!filters.role || event.actor === filters.role || event.toActor === filters.role) &&
      (!filters.category || event.category === filters.category) &&
      (!filters.run || eventRun(event, leases) === filters.run) &&
      (!search ||
        [
          event.kind,
          event.label,
          event.actor,
          event.toActor,
          event.referenceId,
          event.model,
          String(event.sequence),
        ].some((value) => value?.toLowerCase().includes(search))),
  );
}
export function roleState(role: string, leases: readonly Lease[], stale: boolean): string {
  if (stale) return 'Stale';
  return leases.some((lease) => lease.role === role && lease.state === 'Active')
    ? 'Active inference'
    : 'No active lease observed';
}

export interface SourceWriteReceipt {
  sequence: number;
  runId: string;
  workItemId: string;
  leaseId: string;
  planSha256: string;
  beforeSourceSha256: string;
  afterSourceSha256: string;
  changesSha256: string;
  modelDigest: string;
  responseSha256: string;
  status: 'PersistedNotVerified';
  repair?: {
    jobId: string;
    bindingSha256: string;
    parentRunId: string;
    parentSourceSha256: string;
    parentLineageSha256: string;
    childLineageSha256: string;
    mode: string;
    stage: number | null;
    stageCount: number | null;
    decisionId: string | null;
    sessionId: string | null;
    admissionSha256: string | null;
  };
}

export function sourceWriteReceipt(
  value: unknown,
  expectedLease: string,
): SourceWriteReceipt | null {
  if (!value || typeof value !== 'object') return null;
  const v = value as Record<string, unknown>;
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  if (
    typeof v.sequence !== 'number' ||
    !Number.isSafeInteger(v.sequence) ||
    v.sequence <= 0 ||
    typeof v.runId !== 'string' ||
    !runId.test(v.runId) ||
    typeof v.workItemId !== 'string' ||
    !(
      /^[a-zA-Z0-9_-]{1,48}$/.test(v.workItemId) ||
      /^repair:[a-f0-9]{32}(?::[1-3])?$/.test(v.workItemId)
    ) ||
    typeof v.leaseId !== 'string' ||
    !runId.test(v.leaseId) ||
    v.leaseId !== expectedLease ||
    v.status !== 'PersistedNotVerified' ||
    !hash(v.planSha256) ||
    !hash(v.beforeSourceSha256) ||
    !hash(v.afterSourceSha256) ||
    !hash(v.changesSha256) ||
    !hash(v.modelDigest) ||
    !hash(v.responseSha256)
  )
    return null;
  let repair: SourceWriteReceipt['repair'];
  if (v.repair != null) {
    if (typeof v.repair !== 'object') return null;
    const r = v.repair as Record<string, unknown>;
    const id = (s: unknown): s is string => typeof s === 'string' && runId.test(s);
    if (
      !id(r.jobId) ||
      !id(r.parentRunId) ||
      r.parentRunId === v.runId ||
      !hash(r.bindingSha256) ||
      !hash(r.parentSourceSha256) ||
      !hash(r.parentLineageSha256) ||
      !hash(r.childLineageSha256) ||
      !['Ordinary', 'StagedAtomic', 'Delegated', 'Lineage'].includes(String(r.mode)) ||
      !(r.decisionId === null || id(r.decisionId)) ||
      !(r.sessionId === null || id(r.sessionId)) ||
      !(r.admissionSha256 === null || hash(r.admissionSha256))
    )
      return null;
    if (
      r.mode === 'StagedAtomic'
        ? !(
            typeof r.stage === 'number' &&
            Number.isInteger(r.stage) &&
            r.stage >= 1 &&
            typeof r.stageCount === 'number' &&
            Number.isInteger(r.stageCount) &&
            r.stageCount >= r.stage &&
            r.stageCount >= 2 &&
            r.stageCount <= 3 &&
            v.workItemId.endsWith(':' + r.stage)
          )
        : r.stage !== null || r.stageCount !== null
    )
      return null;
    repair = {
      jobId: r.jobId,
      bindingSha256: r.bindingSha256,
      parentRunId: r.parentRunId,
      parentSourceSha256: r.parentSourceSha256,
      parentLineageSha256: r.parentLineageSha256,
      childLineageSha256: r.childLineageSha256,
      mode: String(r.mode),
      stage: r.stage as number | null,
      stageCount: r.stageCount as number | null,
      decisionId: r.decisionId,
      sessionId: r.sessionId,
      admissionSha256: r.admissionSha256,
    };
  }
  if (v.workItemId.startsWith('repair:') && !repair) return null;
  return {
    sequence: v.sequence,
    runId: v.runId,
    workItemId: v.workItemId,
    leaseId: v.leaseId,
    planSha256: v.planSha256,
    beforeSourceSha256: v.beforeSourceSha256,
    afterSourceSha256: v.afterSourceSha256,
    changesSha256: v.changesSha256,
    modelDigest: v.modelDigest,
    responseSha256: v.responseSha256,
    status: v.status,
    ...(repair ? { repair } : {}),
  };
}

export interface ProviderCompletion {
  done: boolean | null;
  doneReason: string | null;
  promptEvalCount: number | null;
  evalCount: number | null;
  totalDuration: number | null;
  loadDuration: number | null;
  promptEvalDuration: number | null;
  evalDuration: number | null;
}
export interface ProviderMetadata {
  messages: { role: string; characters: number }[];
  requestBytes: number;
  outcome: string;
  httpStatus: number | null;
  completion: ProviderCompletion | null;
  wire?: { streaming: boolean; bytes: number; frames: number; answerCharacters: number };
}
export function providerMetadata(event: ActivityEvent): ProviderMetadata | null {
  const trace = operationalTrace(event);
  if (trace?.stage !== 'ProviderObserved' || !trace.leaseId) return null;
  const p = (event.payload as Record<string, unknown>).provider;
  if (!p || typeof p !== 'object') return null;
  const v = p as Record<string, unknown>;
  const count = (n: unknown): n is number =>
    typeof n === 'number' && Number.isSafeInteger(n) && n >= 0;
  const optionalCount = (n: unknown): n is number | null => n === null || count(n);
  if (
    !Array.isArray(v.messages) ||
    v.messages.length < 1 ||
    v.messages.length > 36 ||
    !count(v.requestBytes) ||
    v.requestBytes === 0 ||
    typeof v.outcome !== 'string' ||
    ![
      'AnswerReturned',
      'NativeToolReturned',
      'AnswerRejected',
      'HttpError',
      'RequestFailed',
      'Cancelled',
    ].includes(v.outcome) ||
    !(v.httpStatus === null || (count(v.httpStatus) && v.httpStatus >= 100 && v.httpStatus <= 599))
  )
    return null;
  const messages: ProviderMetadata['messages'] = [];
  for (const row of v.messages) {
    if (
      !row ||
      typeof row !== 'object' ||
      ![
        'system',
        'user',
        'assistant',
        ...((event.payload as Record<string, unknown>).qualifiedProtocol === true ? ['tool'] : []),
      ].includes(row.role) ||
      !count(row.characters) ||
      row.characters > 18_000
    )
      return null;
    messages.push({ role: row.role, characters: row.characters });
  }
  if (
    !messages.some((m) => m.role === 'system') ||
    messages.reduce((sum, m) => sum + m.characters, 0) > 58_000
  )
    return null;
  let completion: ProviderCompletion | null = null;
  if (v.completion !== null) {
    if (!v.completion || typeof v.completion !== 'object') return null;
    const c = v.completion as Record<string, unknown>;
    if (
      !(c.done === null || typeof c.done === 'boolean') ||
      !(
        c.doneReason === null ||
        (typeof c.doneReason === 'string' &&
          ['stop', 'length', 'load', 'unload', 'other'].includes(c.doneReason))
      ) ||
      !optionalCount(c.promptEvalCount) ||
      !optionalCount(c.evalCount) ||
      !optionalCount(c.totalDuration) ||
      !optionalCount(c.loadDuration) ||
      !optionalCount(c.promptEvalDuration) ||
      !optionalCount(c.evalDuration)
    )
      return null;
    completion = {
      done: c.done,
      doneReason: c.doneReason,
      promptEvalCount: c.promptEvalCount,
      evalCount: c.evalCount,
      totalDuration: c.totalDuration,
      loadDuration: c.loadDuration,
      promptEvalDuration: c.promptEvalDuration,
      evalDuration: c.evalDuration,
    };
  }
  let wire: ProviderMetadata['wire'];
  if (v.wire !== undefined) {
    if (
      (event.payload as Record<string, unknown>).qualifiedProtocol !== true ||
      !v.wire ||
      typeof v.wire !== 'object'
    )
      return null;
    const w = v.wire as Record<string, unknown>;
    if (
      typeof w.streaming !== 'boolean' ||
      !count(w.bytes) ||
      w.bytes > 2 * 1024 * 1024 ||
      !count(w.frames) ||
      w.frames > 8192 ||
      !count(w.answerCharacters) ||
      w.answerCharacters > 130_000
    )
      return null;
    wire = {
      streaming: w.streaming,
      bytes: w.bytes,
      frames: w.frames,
      answerCharacters: w.answerCharacters,
    };
  }
  return {
    messages,
    requestBytes: v.requestBytes,
    outcome: v.outcome,
    httpStatus: v.httpStatus,
    completion,
    ...(wire ? { wire } : {}),
  };
}

export interface ContextManifest {
  planSha256: string;
  specificationSha256: string;
  architectureSha256: string;
  launchPreparation: boolean;
  perFileLimit: number;
  totalBudget: number;
  categories: string[];
  sourceFiles: {
    sha256: string;
    originalCharacters: number;
    includedCharacters: number;
    reason: string;
  }[];
}

export function contextManifest(event: ActivityEvent): ContextManifest | null {
  const trace = operationalTrace(event);
  if (trace?.stage !== 'RoundStarted') return null;
  const raw = (event.payload as Record<string, unknown>).contextManifest;
  if (!raw || typeof raw !== 'object') return null;
  const v = raw as Record<string, unknown>;
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  const count = (n: unknown): n is number =>
    typeof n === 'number' && Number.isSafeInteger(n) && n >= 0;
  if (
    !hash(v.planSha256) ||
    !hash(v.specificationSha256) ||
    !hash(v.architectureSha256) ||
    typeof v.launchPreparation !== 'boolean' ||
    v.perFileLimit !== (v.launchPreparation ? 600 : 12000) ||
    v.totalBudget !== (v.launchPreparation ? 1600 : 14000) ||
    !Array.isArray(v.categories) ||
    v.categories.length !== trace.hostMessageCount ||
    !Array.isArray(v.sourceFiles) ||
    v.sourceFiles.length > 12
  )
    return null;
  const categories = v.categories;
  const perFileLimit = v.launchPreparation ? 600 : 12000;
  const totalBudget = v.launchPreparation ? 1600 : 14000;
  const initial = [
    'Objective',
    'ApprovedSpecification',
    'ApprovedArchitecture',
    'ApprovedPlan',
    'AssignedTask',
    'IntegrationRequirement',
    'PriorSource',
  ];
  if (v.launchPreparation) initial.push('LaunchPreparation');
  if (
    categories.length < initial.length ||
    !initial.every((category, i) => categories[i] === category)
  )
    return null;
  let next = initial.length;
  if (categories[next] === 'KnowledgeReference') {
    const begin = next;
    while (categories[next] === 'KnowledgeReference') next++;
    if (next - begin > 8 || categories[next++] !== 'KnowledgeQuestion') return null;
  }
  if (
    categories.length - next > 4 ||
    !categories
      .slice(next)
      .every((category) =>
        ['AtlasConsultation', 'ContractCorrection', 'TransportCorrection'].includes(category),
      )
  )
    return null;
  let remaining: number = totalBudget;
  const sourceFiles: ContextManifest['sourceFiles'] = [];
  for (const f of v.sourceFiles) {
    if (
      !f ||
      typeof f !== 'object' ||
      !hash(f.sha256) ||
      !count(f.originalCharacters) ||
      f.originalCharacters > 16000 ||
      !count(f.includedCharacters)
    )
      return null;
    const included = Math.min(f.originalCharacters, perFileLimit, remaining);
    const reason =
      included === f.originalCharacters
        ? 'Complete'
        : included === Math.min(f.originalCharacters, perFileLimit)
          ? 'PerFileLimit'
          : 'TotalBudget';
    if (f.includedCharacters !== included || f.reason !== reason) return null;
    remaining -= included;
    sourceFiles.push({
      sha256: f.sha256,
      originalCharacters: f.originalCharacters,
      includedCharacters: included,
      reason,
    });
  }
  return {
    planSha256: v.planSha256,
    specificationSha256: v.specificationSha256,
    architectureSha256: v.architectureSha256,
    launchPreparation: v.launchPreparation,
    perFileLimit,
    totalBudget,
    categories: [...categories],
    sourceFiles,
  };
}

export interface DecisionReceipt {
  phase: string;
  outcome: string;
  code: string | null;
  category: string | null;
  tool: string | null;
  sourceRevision: string | null;
  resultCount: number | null;
  consultationOrdinal: number | null;
  consultationLimit: number | null;
  willRetry: boolean | null;
}
const rejectionCategories = new Set([
  'EMPTY_RESPONSE',
  'OUTPUT_TOO_LONG',
  'ROOT_SHAPE',
  'EXTRA_FIELDS',
  'SUMMARY',
  'FILES_COUNT',
  'FILE_SHAPE',
  'FILE_EXTRA_FIELDS',
  'FILE_PATH',
  'FILE_PURPOSE',
  'FILE_CONTENT',
  'VERIFICATION_NOTES',
  'SOURCE_SYNTAX',
  'SOURCE_CONTRACT',
  'JSON_SYNTAX',
  'STATIC_WEB_PATH',
  'STATIC_WEB_ENTRY',
  'OUTPUT_TRUNCATED',
  'MODEL_THINKING_ONLY',
  'EMPTY_OR_INVALID_RESPONSE',
  'STATIC_WEB_ASSET_LINKS',
  'INCOMPLETE_SOURCE_PLACEHOLDER',
  'TASK_SOURCE_CONTRACT',
]);
const decisionCodes = new Set([
  'MODEL_OUTPUT_REJECTED',
  'MODEL_OUTPUT_TRUNCATED',
  'MODEL_OUTPUT_ABORTED',
  'MODEL_THINKING_ONLY',
  'ATLAS_TOOL_LIMIT',
  'LOCAL_MODEL_UNAVAILABLE',
  'MODEL_NOT_INSTALLED',
  'INVALID_STATE',
  'INVALID_INPUT',
  'OTHER',
  'INFERENCE_LEASE_INTERRUPTED',
  'DELEGATION_NOT_AUTHORIZED',
  'AGENT_CAPABILITY_DENIED',
  'STALE_SOURCE_RUN',
  'SOURCE_CHANGED',
  'SOURCE_SCOPE_CHANGED',
  'STALE_REVISION',
  'STALE_DELEGATION_POLICY',
  'APPROVAL_MISMATCH',
  'INFERENCE_QUEUE_FULL',
  'INFERENCE_QUEUE_TIMEOUT',
  'REQUEST_CANCELLED',
]);
export function decisionReceipt(event: ActivityEvent): DecisionReceipt | null {
  const trace = operationalTrace(event);
  if (!trace) return null;
  const raw = (event.payload as Record<string, unknown>).decision;
  if (!raw || typeof raw !== 'object') return null;
  const d = raw as Record<string, unknown>;
  const allowed = (value: unknown, set: Set<string>): value is string | null =>
    value === null || (typeof value === 'string' && set.has(value));
  const count = (value: unknown, min: number, max: number): value is number | null =>
    value === null ||
    (typeof value === 'number' && Number.isInteger(value) && value >= min && value <= max);
  if (
    !allowed(d.code, decisionCodes) ||
    !allowed(d.category, rejectionCategories) ||
    !allowed(
      d.tool,
      new Set(['atlas.find_symbols', 'atlas.get_relationships', 'atlas.source_excerpt']),
    ) ||
    !(
      d.sourceRevision === null ||
      (typeof d.sourceRevision === 'string' && /^[a-f0-9]{64}$/.test(d.sourceRevision))
    ) ||
    !count(d.resultCount, 0, 16) ||
    !count(d.consultationOrdinal, 1, 2) ||
    !count(d.consultationLimit, 1, 2) ||
    !(d.willRetry === null || typeof d.willRetry === 'boolean')
  )
    return null;
  const atlas = trace.stage === 'ConsultationAppended';
  if (atlas) {
    if (
      d.phase !== 'Atlas' ||
      d.outcome !== 'Completed' ||
      d.code !== null ||
      d.category !== null ||
      d.willRetry !== null
    )
      return null;
    const fields = [
      d.tool,
      d.sourceRevision,
      d.resultCount,
      d.consultationOrdinal,
      d.consultationLimit,
    ];
    if (
      !fields.every((v) => v === null) &&
      (fields.some((v) => v === null) || d.consultationOrdinal! > d.consultationLimit!)
    )
      return null;
  } else {
    if (
      [d.tool, d.sourceRevision, d.resultCount, d.consultationOrdinal, d.consultationLimit].some(
        (v) => v !== null,
      )
    )
      return null;
    switch (trace.stage) {
      case 'ValidationRejected':
        if (
          d.phase !== 'Validation' ||
          d.outcome !== 'Rejected' ||
          d.code !== 'MODEL_OUTPUT_REJECTED' ||
          typeof d.willRetry !== 'boolean'
        )
          return null;
        break;
      case 'TransportRejected':
        if (
          d.phase !== 'Transport' ||
          d.outcome !== 'Rejected' ||
          d.code === null ||
          d.category !== null ||
          d.willRetry === true
        )
          return null;
        break;
      case 'CorrectionAppended':
        if (
          !['Transport', 'Validation'].includes(String(d.phase)) ||
          d.outcome !== 'CorrectionAppended' ||
          d.code !== null ||
          d.category !== null ||
          d.willRetry !== true
        )
          return null;
        break;
      case 'CandidateAccepted':
        if (
          d.phase !== 'Validation' ||
          d.outcome !== 'Accepted' ||
          d.code !== null ||
          d.category !== null ||
          d.willRetry !== null
        )
          return null;
        break;
      case 'InvocationStopped':
        if (
          d.phase !== 'Invocation' ||
          d.outcome !== 'Stopped' ||
          d.code === null ||
          d.category !== null ||
          d.willRetry !== null
        )
          return null;
        break;
      default:
        return null;
    }
  }
  return {
    phase: String(d.phase),
    outcome: String(d.outcome),
    code: d.code,
    category: d.category,
    tool: d.tool,
    sourceRevision: d.sourceRevision,
    resultCount: d.resultCount,
    consultationOrdinal: d.consultationOrdinal,
    consultationLimit: d.consultationLimit,
    willRetry: d.willRetry,
  };
}

export interface LineageReceipt {
  jobId: string;
  repairJobId: string;
  leaseId: string;
  role: string;
  model: string;
  referenceSha256: string;
  modelDigest: string;
  responseSha256: string;
  bindingSha256: string;
  verdictsSha256: string;
  proposalSha256: string;
  parentRunId: string;
  parentSourceSha256: string;
  parentLineageSha256: string;
  childRunId: string;
  childSourceSha256: string;
  childLineageSha256: string;
  verdict: string;
  jobState: string;
  status: 'PersistedStaticRecheck';
  handoff: {
    receiptSha256: string;
    previousSessionId: string;
    childSessionId: string;
    admission: number;
  } | null;
}

export function lineageReceipt(
  value: unknown,
  expected: {
    jobId: string;
    leaseId: string;
    role: string;
    model: string;
    referenceSha256: string;
    sourceSha256: string;
  },
): LineageReceipt | null {
  if (!value || typeof value !== 'object') return null;
  const v = value as Record<string, unknown>;
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  const id = (s: unknown): s is string => typeof s === 'string' && runId.test(s);
  if (
    v.jobId !== expected.jobId ||
    !id(v.jobId) ||
    v.leaseId !== expected.leaseId ||
    !id(v.leaseId) ||
    v.role !== expected.role ||
    !['LeadSoftwareEngineer', 'QaEngineer'].includes(expected.role) ||
    v.model !== expected.model ||
    v.referenceSha256 !== expected.referenceSha256 ||
    v.childSourceSha256 !== expected.sourceSha256 ||
    v.status !== 'PersistedStaticRecheck' ||
    !['Addressed', 'NotAddressed', 'UnableToDetermine'].includes(String(v.verdict)) ||
    !['Queued', 'Admitted', 'Running', 'Succeeded', 'Failed', 'Interrupted', 'Cancelled'].includes(
      String(v.jobState),
    ) ||
    !id(v.repairJobId) ||
    !id(v.parentRunId) ||
    !id(v.childRunId) ||
    v.parentRunId === v.childRunId ||
    !hash(v.referenceSha256) ||
    !hash(v.modelDigest) ||
    !hash(v.responseSha256) ||
    !hash(v.bindingSha256) ||
    !hash(v.verdictsSha256) ||
    !hash(v.proposalSha256) ||
    !hash(v.parentSourceSha256) ||
    !hash(v.parentLineageSha256) ||
    !hash(v.childSourceSha256) ||
    !hash(v.childLineageSha256)
  )
    return null;
  let handoff: LineageReceipt['handoff'] = null;
  if (v.handoff !== null) {
    if (!v.handoff || typeof v.handoff !== 'object') return null;
    const h = v.handoff as Record<string, unknown>;
    if (
      !hash(h.receiptSha256) ||
      !id(h.previousSessionId) ||
      !id(h.childSessionId) ||
      h.previousSessionId === h.childSessionId ||
      typeof h.admission !== 'number' ||
      !Number.isInteger(h.admission) ||
      h.admission < 1 ||
      h.admission > 8
    )
      return null;
    handoff = {
      receiptSha256: h.receiptSha256,
      previousSessionId: h.previousSessionId,
      childSessionId: h.childSessionId,
      admission: h.admission,
    };
  }
  return {
    jobId: v.jobId,
    repairJobId: v.repairJobId,
    leaseId: v.leaseId,
    role: expected.role,
    model: expected.model,
    referenceSha256: v.referenceSha256,
    modelDigest: v.modelDigest,
    responseSha256: v.responseSha256,
    bindingSha256: v.bindingSha256,
    verdictsSha256: v.verdictsSha256,
    proposalSha256: v.proposalSha256,
    parentRunId: v.parentRunId,
    parentSourceSha256: v.parentSourceSha256,
    parentLineageSha256: v.parentLineageSha256,
    childRunId: v.childRunId,
    childSourceSha256: v.childSourceSha256,
    childLineageSha256: v.childLineageSha256,
    verdict: String(v.verdict),
    jobState: String(v.jobState),
    status: v.status,
    handoff,
  };
}

export interface OrdinaryRecheckReceipt {
  jobId: string;
  repairJobId: string;
  leaseId: string;
  role: string;
  model: string;
  referenceSha256: string;
  modelDigest: string;
  responseSha256: string;
  sourceSha256: string;
  lineageSha256: string;
  verdictsSha256: string;
  jobState: string;
  findings: { reviewId: string; findingIndex: number; pathSha256: string; verdict: string }[];
}

export function ordinaryRecheckReceipt(
  value: unknown,
  expected: {
    jobId: string;
    leaseId: string;
    role: string;
    model: string;
    referenceSha256: string;
    sourceSha256: string;
  },
): OrdinaryRecheckReceipt | null {
  if (!value || typeof value !== 'object') return null;
  const v = value as Record<string, unknown>;
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  const id = (s: unknown): s is string => typeof s === 'string' && runId.test(s);
  if (
    !id(v.jobId) ||
    v.jobId !== expected.jobId ||
    !id(v.leaseId) ||
    v.leaseId !== expected.leaseId ||
    !id(v.repairJobId) ||
    !['LeadSoftwareEngineer', 'QaEngineer'].includes(expected.role) ||
    v.role !== expected.role ||
    v.model !== expected.model ||
    v.referenceSha256 !== expected.referenceSha256 ||
    v.sourceSha256 !== expected.sourceSha256 ||
    !hash(v.referenceSha256) ||
    !hash(v.sourceSha256) ||
    !hash(v.modelDigest) ||
    !hash(v.responseSha256) ||
    !hash(v.lineageSha256) ||
    !hash(v.verdictsSha256) ||
    v.status !== 'PersistedStaticRecheck' ||
    !['Running', 'Succeeded', 'Failed', 'Interrupted', 'Cancelled'].includes(String(v.jobState)) ||
    !Array.isArray(v.findings) ||
    v.findings.length < 1 ||
    v.findings.length > 200
  )
    return null;
  const findings: OrdinaryRecheckReceipt['findings'] = [];
  for (const row of v.findings) {
    if (
      !row ||
      !id(row.reviewId) ||
      !Number.isSafeInteger(row.findingIndex) ||
      row.findingIndex < 0 ||
      !hash(row.pathSha256) ||
      !['Addressed', 'NotAddressed', 'UnableToDetermine'].includes(row.verdict)
    )
      return null;
    findings.push({
      reviewId: row.reviewId,
      findingIndex: row.findingIndex,
      pathSha256: row.pathSha256,
      verdict: row.verdict,
    });
  }
  return {
    jobId: v.jobId,
    repairJobId: v.repairJobId,
    leaseId: v.leaseId,
    role: expected.role,
    model: expected.model,
    referenceSha256: v.referenceSha256,
    modelDigest: v.modelDigest,
    responseSha256: v.responseSha256,
    sourceSha256: v.sourceSha256,
    lineageSha256: v.lineageSha256,
    verdictsSha256: v.verdictsSha256,
    jobState: String(v.jobState),
    findings,
  };
}

const roleContextCategories = new Set([
  'Objective',
  'InterviewOwnerTurn',
  'InterviewAgentTurn',
  'SpecificationRequest',
  'ArchitectureTopicObjectiveSpecification',
  'ArchitectureTopicObjective',
  'ApprovedSpecification',
  'ApprovedArchitecture',
  'ApprovedPlan',
  'ApprovedCriteria',
  'AssignmentReviewEvidence',
  'CurrentWorkPlan',
  'ClassifiedFindings',
  'AuthorizedReplacementFiles',
  'OtherSourceMetadata',
  'ProjectedRepairSource',
  'RecheckFindings',
  'RepairedFiles',
  'DraftFileAndPriorExcerpts',
  'SourceInventory',
  'AssignedFile',
  'SourceStatus',
  'CompanionFiles',
  'ExactLineageEvidence',
  'ExactIssueEvidence',
  'EvaluatorCriterionEvidence',
  'DelegatedFindingEvidence',
  'McpQuestion',
  'McpReturnedResult',
  'KnowledgeReference',
  'KnowledgeQuestion',
  'TransportCorrection',
  'ContractCorrection',
  'AtlasConsultation',
]);

export function roleContext(event: ActivityEvent): string[] | null {
  const trace = operationalTrace(event);
  if (!observedOperation(event) || trace?.stage !== 'RoundStarted') return null;
  const rows = (event.payload as Record<string, unknown>).roleContext;
  if (
    !Array.isArray(rows) ||
    rows.length < 1 ||
    rows.length > 80 ||
    rows.length !== trace.hostMessageCount ||
    !rows.every((row) => typeof row === 'string' && roleContextCategories.has(row))
  )
    return null;
  return [...rows];
}

// Ordinary artifact receipts can be read from the durable store after the live lease cache
// is evicted. This is an allowlisted, metadata-only projection, not a verification result.
const ordinaryArtifacts: Record<string, readonly [string, string]> = {
  ProductOwnerInterview: ['ProductOwner', 'InterviewMessage'],
  ProductOwnerSpecification: ['ProductOwner', 'Specification'],
  SolutionArchitectRecommendation: ['SolutionArchitect', 'ArchitectureDecision'],
  TechnicalLeadPlan: ['TechnicalLead', 'ImplementationPlan'],
  TechnicalLeadReorganization: ['TechnicalLead', 'WorkPlanRevision'],
  DraftManifest: ['SoftwareEngineer', 'DraftManifestDecision'],
  DraftFile: ['SoftwareEngineer', 'DraftFile'],
  HtmlPreview: ['SoftwareEngineer', 'HtmlArtifact'],
};
export function ordinaryArtifactOperation(operation: string): boolean {
  return Object.hasOwn(ordinaryArtifacts, operation);
}

export interface OrdinaryArtifactScope {
  projectId: string;
  invocationId: string;
  leaseId: string;
  round: number;
  attempt: number;
  operation: string;
  role: string;
  model: string;
  referenceSha256: string;
  sourceSha256: string | null;
}

export interface OrdinaryArtifactReceipt extends OrdinaryArtifactScope {
  modelDigest: string | null;
  responseSha256: string | null;
  evidenceSequence: number;
  artifactType: string;
  artifactId: string;
  artifactSequence: number | null;
  artifactSha256: string;
  status: 'PersistedArtifact' | 'PersistedManifestDecision';
  handoffs: { sequence: number; kind: string; actor: string; recipient: string }[];
}

export function ordinaryArtifactReceipt(
  value: unknown,
  expected: OrdinaryArtifactScope,
): OrdinaryArtifactReceipt | null {
  if (!value || typeof value !== 'object' || !ordinaryArtifactOperation(expected.operation))
    return null;
  const v = value as Record<string, unknown>;
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  const id = (s: unknown): s is string => typeof s === 'string' && runId.test(s);
  const positive = (s: unknown): s is number =>
    typeof s === 'number' && Number.isSafeInteger(s) && s > 0;
  const [role, type] = ordinaryArtifacts[expected.operation];
  if (
    role !== expected.role ||
    v.artifactType !== type ||
    !id(v.projectId) ||
    !id(v.invocationId) ||
    !id(v.leaseId) ||
    !positive(v.round) ||
    !positive(v.attempt) ||
    !positive(v.evidenceSequence) ||
    !hash(v.referenceSha256) ||
    !(v.sourceSha256 === null || hash(v.sourceSha256)) ||
    !hash(v.artifactSha256) ||
    !(
      (v.modelDigest === null && v.responseSha256 === null) ||
      (hash(v.modelDigest) && hash(v.responseSha256))
    ) ||
    v.status !==
      (type === 'DraftManifestDecision' ? 'PersistedManifestDecision' : 'PersistedArtifact') ||
    Object.entries(expected).some(([key, field]) => v[key] !== field)
  )
    return null;
  const artifactId = v.artifactId;
  if (
    ['Specification', 'ArchitectureDecision', 'ImplementationPlan', 'WorkPlanRevision'].includes(
      type,
    )
  ) {
    if (!hash(artifactId) || (type !== 'WorkPlanRevision' && artifactId !== v.artifactSha256))
      return null;
  } else if (!id(artifactId) || (type === 'InterviewMessage' && artifactId !== expected.projectId))
    return null;
  if (type === 'HtmlArtifact' ? v.artifactSequence !== null : !positive(v.artifactSequence))
    return null;
  if (!Array.isArray(v.handoffs) || v.handoffs.length > 2) return null;
  const handoffs: OrdinaryArtifactReceipt['handoffs'] = [];
  for (const raw of v.handoffs) {
    if (!raw || typeof raw !== 'object') return null;
    const h = raw as Record<string, unknown>;
    if (
      !positive(h.sequence) ||
      typeof h.kind !== 'string' ||
      typeof h.actor !== 'string' ||
      typeof h.recipient !== 'string'
    )
      return null;
    const signature = [type, h.kind, h.actor, h.recipient].join(':');
    const before = h.sequence < v.evidenceSequence;
    const after = h.sequence > v.evidenceSequence;
    if (
      !(
        (before &&
          [
            'ArchitectureDecision:ArchitectureProposalSaved:SolutionArchitect:HumanOwner',
            'ImplementationPlan:PlanProposed:TechnicalLead:HumanOwner',
          ].includes(signature)) ||
        (after &&
          [
            'Specification:SpecificationHandoff:ProductOwner:SolutionArchitect',
            'ImplementationPlan:PlanApproved:HumanOwner:TechnicalLead',
            'WorkPlanRevision:WorkPlanRevised:TechnicalLead:HumanOwner',
          ].includes(signature))
      ) ||
      handoffs.some((row) => row.kind === h.kind || row.sequence >= (h.sequence as number))
    )
      return null;
    handoffs.push({ sequence: h.sequence, kind: h.kind, actor: h.actor, recipient: h.recipient });
  }
  return {
    ...expected,
    modelDigest: v.modelDigest as string | null,
    responseSha256: v.responseSha256 as string | null,
    evidenceSequence: v.evidenceSequence,
    artifactType: type,
    artifactId: artifactId as string,
    artifactSequence: v.artifactSequence as number | null,
    artifactSha256: v.artifactSha256,
    status: type === 'DraftManifestDecision' ? 'PersistedManifestDecision' : 'PersistedArtifact',
    handoffs,
  };
}
