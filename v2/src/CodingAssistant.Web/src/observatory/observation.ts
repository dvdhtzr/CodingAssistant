export const roles = [
  ['ProductOwner', 'Product Owner'], ['SolutionArchitect', 'Solution Architect'],
  ['TechnicalLead', 'Technical Lead'], ['SoftwareEngineer', 'Software Engineer'],
  ['LeadSoftwareEngineer', 'Lead Software Engineer'], ['QaEngineer', 'QA Engineer'],
] as const;

export interface Project { id: string; title: string }
export interface RoleModel { role: string; model: string; source: string; overridden: boolean }
export interface ActivityEvent {
  sequence: number; kind: string; category: string; label: string; origin: string;
  actor: string; toActor: string | null; referenceType: string | null; referenceId: string | null;
  referenceSequence: number | null; sourceSha256: string | null; model: string | null;
  payload: unknown; createdUtc: string;
}
export interface Lease {
  id: string; role: string; referenceId: string; model: string; state: string;
  startedUtc: string; finishedUtc: string | null;
}
export interface ActivityPage { events: ActivityEvent[]; nextAfter: number }
export interface Feed { events: ActivityEvent[]; cursor: number; evicted: number }
export interface Filters { role: string; category: string; search: string; run: string }

export const pageSize = 200;
export const retainedLimit = 10_000;
export const emptyFeed = (): Feed => ({ events: [], cursor: 0, evicted: 0 });

export function appendPage(feed: Feed, page: ActivityPage, limit = retainedLimit): Feed {
  let cursor = feed.cursor;
  if (!Array.isArray(page.events) || page.events.length > pageSize) throw new Error('Invalid activity page');
  for (const event of page.events) {
    if (!Number.isSafeInteger(event.sequence) || event.sequence <= cursor) throw new Error('Invalid activity order');
    cursor = event.sequence;
  }
  if (page.nextAfter !== cursor) throw new Error('Invalid activity cursor');
  if (!page.events.length) return feed;
  const combined = [...feed.events, ...page.events];
  const evicted = Math.max(0, combined.length - limit);
  return { events: combined.slice(evicted), cursor, evicted: feed.evicted + evicted };
}

const engineeringReference = /^engineering:([a-f0-9]{32}):[^:]+$/;
const runId = /^[a-f0-9]{32}$/;
const traceStages = new Set(['InvocationStarted', 'RoundStarted', 'LeaseLinked', 'ProviderObserved', 'TransportReturned',
  'TransportRejected', 'CorrectionAppended', 'ConsultationAppended', 'CandidateAccepted',
  'InvocationStopped', 'InvocationCancelled']);
export interface OperationalTraceDetail {
  stage: string; round: number; attempt: number; leaseId: string | null; hostMessageCount: number | null;
}
export function operationalTrace(event: ActivityEvent): OperationalTraceDetail | null {
  if (event.kind !== 'ObservatoryInvocationObserved' || event.referenceType !== 'ObservatoryInvocation' ||
      event.actor !== 'SoftwareEngineer' || event.origin !== 'HostObservation' ||
      !runId.test(event.referenceId ?? '') || !event.payload || typeof event.payload !== 'object') return null;
  const p = event.payload as Record<string, unknown>;
  const count = (v: unknown): v is number => typeof v === 'number' && Number.isSafeInteger(v) && v >= 0;
  if (p.schemaVersion !== 1 || typeof p.stage !== 'string' || !traceStages.has(p.stage) ||
      !count(p.round) || !count(p.attempt) ||
      !(p.leaseId === null || typeof p.leaseId === 'string' && runId.test(p.leaseId)) ||
      !(p.hostMessageCount === null || count(p.hostMessageCount))) return null;
  return { stage: p.stage, round: p.round, attempt: p.attempt, leaseId: p.leaseId,
    hostMessageCount: p.hostMessageCount };
}
export interface WorkBinding { runId: string; workItemId: string; jobId: string }
export function observedWorkBinding(event: ActivityEvent): WorkBinding | null {
  if (!operationalTrace(event)) return null;
  const raw = (event.payload as Record<string, unknown>).workBinding;
  if (!raw || typeof raw !== 'object') return null;
  const value = raw as Record<string, unknown>;
  if (typeof value.runId !== 'string' || !runId.test(value.runId) ||
      typeof value.jobId !== 'string' || !runId.test(value.jobId) ||
      typeof value.workItemId !== 'string' || value.workItemId.length < 2 || value.workItemId.length > 48 ||
      !/^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/.test(value.workItemId)) return null;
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
    return lease && (lease.role !== 'SoftwareEngineer' || lease.referenceId !== workReference(binding)) ? null : binding.runId;
  }
  const reference = event.referenceId ?? '';
  if (['EngineeringRun', 'EngineeringMessage'].includes(event.referenceType ?? '') && runId.test(reference)) return reference;
  if (event.referenceType === 'OllamaQueue') return engineeringReference.exec(reference)?.[1] ?? null;
  if (event.referenceType === 'OllamaRequest') {
    const lease = leases.get(reference);
    return lease ? leaseRun(lease) : null;
  }
  return null;
}
export function visibleEvents(events: readonly ActivityEvent[], filters: Filters, leases: ReadonlyMap<string, Lease>) {
  const search = filters.search.trim().toLowerCase();
  return events.filter(event =>
    (!filters.role || event.actor === filters.role || event.toActor === filters.role) &&
    (!filters.category || event.category === filters.category) &&
    (!filters.run || eventRun(event, leases) === filters.run) &&
    (!search || [event.kind, event.label, event.actor, event.toActor, event.referenceId, event.model, String(event.sequence)]
      .some(value => value?.toLowerCase().includes(search))));
}
export function roleState(role: string, leases: readonly Lease[], stale: boolean): string {
  if (stale) return 'Stale';
  return leases.some(lease => lease.role === role && lease.state === 'Active') ? 'Active inference' : 'No active lease observed';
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
}

export function sourceWriteReceipt(value: unknown, expectedLease: string): SourceWriteReceipt | null {
  if (!value || typeof value !== 'object') return null;
  const v = value as Record<string, unknown>;
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  if (typeof v.sequence !== 'number' || !Number.isSafeInteger(v.sequence) || v.sequence <= 0 ||
      typeof v.runId !== 'string' || !runId.test(v.runId) ||
      typeof v.workItemId !== 'string' || !/^[a-zA-Z0-9_-]{1,48}$/.test(v.workItemId) ||
      typeof v.leaseId !== 'string' || !runId.test(v.leaseId) || v.leaseId !== expectedLease ||
      v.status !== 'PersistedNotVerified' || !hash(v.planSha256) || !hash(v.beforeSourceSha256) ||
      !hash(v.afterSourceSha256) || !hash(v.changesSha256) || !hash(v.modelDigest) || !hash(v.responseSha256)) return null;
  return { sequence: v.sequence, runId: v.runId, workItemId: v.workItemId, leaseId: v.leaseId,
    planSha256: v.planSha256, beforeSourceSha256: v.beforeSourceSha256, afterSourceSha256: v.afterSourceSha256,
    changesSha256: v.changesSha256, modelDigest: v.modelDigest, responseSha256: v.responseSha256, status: v.status };
}

export interface ProviderCompletion {
  done: boolean | null; doneReason: string | null;
  promptEvalCount: number | null; evalCount: number | null;
  totalDuration: number | null; loadDuration: number | null;
  promptEvalDuration: number | null; evalDuration: number | null;
}
export interface ProviderMetadata {
  messages: { role: string; characters: number }[];
  requestBytes: number; outcome: string; httpStatus: number | null;
  completion: ProviderCompletion | null;
}
export function providerMetadata(event: ActivityEvent): ProviderMetadata | null {
  const trace = operationalTrace(event);
  if (trace?.stage !== 'ProviderObserved' || !trace.leaseId) return null;
  const p = (event.payload as Record<string, unknown>).provider;
  if (!p || typeof p !== 'object') return null;
  const v = p as Record<string, unknown>;
  const count = (n: unknown): n is number => typeof n === 'number' && Number.isSafeInteger(n) && n >= 0;
  const optionalCount = (n: unknown): n is number | null => n === null || count(n);
  if (!Array.isArray(v.messages) || v.messages.length < 1 || v.messages.length > 36 ||
      !count(v.requestBytes) || v.requestBytes === 0 ||
      typeof v.outcome !== 'string' || !['AnswerReturned', 'AnswerRejected', 'HttpError', 'RequestFailed', 'Cancelled'].includes(v.outcome) ||
      !(v.httpStatus === null || count(v.httpStatus) && v.httpStatus >= 100 && v.httpStatus <= 599)) return null;
  const messages: ProviderMetadata['messages'] = [];
  for (const row of v.messages) {
    if (!row || typeof row !== 'object' || !['system', 'user', 'assistant'].includes(row.role) ||
        !count(row.characters) || row.characters > 18_000) return null;
    messages.push({ role: row.role, characters: row.characters });
  }
  if (!messages.some(m => m.role === 'system') || messages.reduce((sum, m) => sum + m.characters, 0) > 58_000) return null;
  let completion: ProviderCompletion | null = null;
  if (v.completion !== null) {
    if (!v.completion || typeof v.completion !== 'object') return null;
    const c = v.completion as Record<string, unknown>;
    if (!(c.done === null || typeof c.done === 'boolean') ||
        !(c.doneReason === null || typeof c.doneReason === 'string' && ['stop', 'length', 'load', 'unload', 'other'].includes(c.doneReason)) ||
        !optionalCount(c.promptEvalCount) || !optionalCount(c.evalCount) || !optionalCount(c.totalDuration) ||
        !optionalCount(c.loadDuration) || !optionalCount(c.promptEvalDuration) || !optionalCount(c.evalDuration)) return null;
    completion = { done: c.done, doneReason: c.doneReason, promptEvalCount: c.promptEvalCount, evalCount: c.evalCount,
      totalDuration: c.totalDuration, loadDuration: c.loadDuration, promptEvalDuration: c.promptEvalDuration, evalDuration: c.evalDuration };
  }
  return { messages, requestBytes: v.requestBytes, outcome: v.outcome, httpStatus: v.httpStatus, completion };
}

export interface ContextManifest {
  planSha256: string; specificationSha256: string; architectureSha256: string;
  launchPreparation: boolean; perFileLimit: number; totalBudget: number;
  categories: string[];
  sourceFiles: { sha256: string; originalCharacters: number; includedCharacters: number; reason: string }[];
}

export function contextManifest(event: ActivityEvent): ContextManifest | null {
  const trace = operationalTrace(event);
  if (trace?.stage !== 'RoundStarted') return null;
  const raw = (event.payload as Record<string, unknown>).contextManifest;
  if (!raw || typeof raw !== 'object') return null;
  const v = raw as Record<string, unknown>;
  const hash = (s: unknown): s is string => typeof s === 'string' && /^[a-f0-9]{64}$/.test(s);
  const count = (n: unknown): n is number => typeof n === 'number' && Number.isSafeInteger(n) && n >= 0;
  if (!hash(v.planSha256) || !hash(v.specificationSha256) || !hash(v.architectureSha256) ||
      typeof v.launchPreparation !== 'boolean' ||
      v.perFileLimit !== (v.launchPreparation ? 600 : 12000) || v.totalBudget !== (v.launchPreparation ? 1600 : 14000) ||
      !Array.isArray(v.categories) || v.categories.length !== trace.hostMessageCount ||
      !Array.isArray(v.sourceFiles) || v.sourceFiles.length > 12) return null;
  const categories = v.categories;
  const perFileLimit = v.launchPreparation ? 600 : 12000;
  const totalBudget = v.launchPreparation ? 1600 : 14000;
  const initial = ['Objective', 'ApprovedSpecification', 'ApprovedArchitecture', 'ApprovedPlan',
    'AssignedTask', 'IntegrationRequirement', 'PriorSource'];
  if (v.launchPreparation) initial.push('LaunchPreparation');
  if (categories.length < initial.length || categories.length > initial.length + 4 ||
      !initial.every((category, i) => categories[i] === category) ||
      !categories.slice(initial.length).every(category => ['AtlasConsultation', 'ContractCorrection', 'TransportCorrection'].includes(category))) return null;
  let remaining: number = totalBudget;
  const sourceFiles: ContextManifest['sourceFiles'] = [];
  for (const f of v.sourceFiles) {
    if (!f || typeof f !== 'object' || !hash(f.sha256) || !count(f.originalCharacters) ||
        f.originalCharacters > 16000 || !count(f.includedCharacters)) return null;
    const included = Math.min(f.originalCharacters, perFileLimit, remaining);
    const reason = included === f.originalCharacters ? 'Complete'
      : included === Math.min(f.originalCharacters, perFileLimit) ? 'PerFileLimit' : 'TotalBudget';
    if (f.includedCharacters !== included || f.reason !== reason) return null;
    remaining -= included;
    sourceFiles.push({ sha256: f.sha256, originalCharacters: f.originalCharacters, includedCharacters: included, reason });
  }
  return { planSha256: v.planSha256, specificationSha256: v.specificationSha256, architectureSha256: v.architectureSha256,
    launchPreparation: v.launchPreparation, perFileLimit, totalBudget,
    categories: [...categories], sourceFiles };
}
