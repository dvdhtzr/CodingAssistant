import { record, text } from './planningModel.ts';
import { safeInteger } from './model.ts';
import {
  id,
  digest,
  flag,
  rows,
  nullable,
  distinct,
  sourcePath,
  noExecution,
  type Run,
  type Policy,
} from './engineeringModel.ts';
import type { ProductSchemas as A } from './generated/advanced.generated.ts';
import type { ProductSchemas as E } from './generated/engineering.generated.ts';
export type SessionBinding = {
  projectId: string;
  runId: string;
  planSha256: string;
  sourceSha256: string;
  lineageSha256: string;
  policyRevision: number;
  policySha256: string;
};
export type BoundSession = {
  id: string;
  revision: number;
  bindingSha256: string;
  current: boolean;
  state: string;
  binding: SessionBinding;
};
function sourceBinding(raw: unknown): SessionBinding {
  const s = record(raw);
  return {
    projectId: id(typeof s.projectId === 'string' ? s.projectId : record(s.projectId).value),
    runId: id(s.runId),
    planSha256: digest(s.planSha256),
    sourceSha256: digest(s.sourceSha256),
    lineageSha256: digest(s.lineageSha256),
    policyRevision: safeInteger(s.policyRevision, 1),
    policySha256: digest(s.policySha256),
  };
}
export function exactSource(raw: unknown, expected: SessionBinding) {
  const s = sourceBinding(raw);
  if (JSON.stringify(s) !== JSON.stringify(expected)) throw Error('Source binding changed');
  return s;
}
export function currentSession(raw: E['CollaborationView'], expected: BoundSession) {
  const s = record(raw);
  noExecution(s, ['executionEnabled', 'repairAuthorized', 'verified']);
  if (
    s.id !== expected.id ||
    safeInteger(s.revision, 1) !== expected.revision ||
    s.bindingSha256 !== expected.bindingSha256 ||
    s.current !== expected.current
  )
    throw Error('Session changed; refresh saved collaboration');
  exactSource(s.binding, expected.binding);
  return raw;
}
export function decisionList(raw: unknown, s: BoundSession) {
  const values = rows(record(raw).decisions, 8, (v) => {
    const d = record(v);
    noExecution(d, ['executionEnabled', 'repairAuthorized', 'verified']);
    if (d.sessionId !== s.id) throw Error('Wrong decision session');
    return {
      id: id(d.id),
      sessionRevision: safeInteger(d.sessionRevision, 1),
      assignmentSequence: safeInteger(d.assignmentSequence, 1),
      requestId: id(d.requestId),
      jobState: text(d.jobState, 80),
      messageSequence: nullable(d.messageSequence, (x) => safeInteger(x, 1)),
      outcome: text(d.outcome, 80),
      reviewDispatchState: text(d.reviewDispatchState, 80),
      reviewId: nullable(d.reviewId, id),
      errorCode: nullable(d.errorCode, (x) => text(x, 120)),
    };
  });
  distinct(values.map((d) => d.id));
  return values;
}
export type Decision = ReturnType<typeof decisionList>[number];
export function decisionMessages(raw: unknown, s: BoundSession) {
  return rows(record(raw).messages, 10000, (v) => {
    const m = record(v);
    if (m.projectId !== s.binding.projectId || m.authorityGranted !== false)
      throw Error('Wrong communication project or authority');
    return {
      sequence: safeInteger(m.sequence, 1),
      sessionId: nullable(m.sessionId, id),
      sessionRevision: safeInteger(m.sessionRevision),
      runId: id(m.runId),
      sourceSha256: digest(m.sourceSha256),
      planSha256: digest(m.planSha256),
      policyRevision: safeInteger(m.policyRevision, 1),
      policySha256: digest(m.policySha256),
      assignmentSequence: safeInteger(m.assignmentSequence, 1),
      kind: text(m.kind, 80),
      from: text(m.fromAgent, 80),
      to: text(m.toAgent, 80),
      summary: text(m.summary, 1200),
      leaseId: nullable(m.leaseId, id),
      hostReason: nullable(m.hostReason ?? null, (x) => text(x, 80)),
    };
  });
}
/** Why the app chose a step itself, in plain words; undefined when the model chose it. */
export function hostChoice(m: Pick<Message, 'hostReason'>): string | undefined {
  if (m.hostReason === null) return undefined;
  const reason: { [key: string]: string } = {
    OnlyAllowedStep: 'it was the only step the saved evidence allowed',
    ModelRepliesRejected: 'every model reply was rejected',
    ModelDidNotAnswer: 'the model did not answer',
  };
  return 'Chosen by the app, not the model: ' + (reason[m.hostReason] ?? m.hostReason) + '.';
}
export type Message = ReturnType<typeof decisionMessages>[number];
export function decisionMessage(d: Decision, s: BoundSession, messages: readonly Message[]) {
  if (d.jobState !== 'Succeeded' || d.messageSequence === null || d.sessionRevision !== s.revision)
    return undefined;
  return messages.find(
    (m) =>
      m.sequence === d.messageSequence &&
      m.sessionId === s.id &&
      m.sessionRevision === s.revision &&
      m.runId === s.binding.runId &&
      m.sourceSha256 === s.binding.sourceSha256 &&
      m.planSha256 === s.binding.planSha256 &&
      m.policyRevision === s.binding.policyRevision &&
      m.policySha256 === s.binding.policySha256 &&
      m.assignmentSequence === d.assignmentSequence &&
      m.from === 'TechnicalLead' &&
      (m.leaseId === null) === (m.hostReason !== null),
  );
}
export function proposalView(raw: unknown, s: BoundSession) {
  return nullable(record(raw).snapshot, (x) => {
    const p = record(x),
      snap = record(p.snapshot);
    noExecution(p, ['executionEnabled', 'sourceWriteAuthorized']);
    if (snap.projectId !== s.binding.projectId) throw Error('Wrong proposal project');
    const findings = rows(snap.findings, 72, (v) => {
      const f = record(v),
        r = record(f.reference);
      return {
        path: sourcePath(r.path),
        index: safeInteger(r.findingIndex),
        issueId: digest(f.issueId),
      };
    });
    distinct(findings.map((f) => f.path + ':' + f.index));
    const classified = rows(p.decisions, 72, (v) => {
      const d = record(v);
      return {
        path: sourcePath(d.path),
        index: safeInteger(d.findingIndex),
        issueId: digest(d.issueId),
      };
    });
    if (
      classified.some(
        (d) =>
          !findings.some(
            (f) => f.path === d.path && f.index === d.index && f.issueId === d.issueId,
          ),
      )
    )
      throw Error('Wrong triage binding');
    const paths = rows(p.candidatePaths, 12, sourcePath);
    distinct(paths);
    return {
      id: id(p.id),
      hash: digest(p.proposalSha256),
      triage: digest(p.triageSha256),
      revision: safeInteger(p.revision),
      current: flag(p.current),
      runId: id(snap.runId),
      source: digest(snap.sourceSha256),
      lineage: digest(snap.lineageSha256),
      plan: digest(snap.planSha256),
      state: text(p.state, 80),
      paths,
      unclassified: findings.filter(
        (f) => !classified.some((d) => d.path === f.path && d.index === f.index),
      ),
    };
  });
}
export type Proposal = NonNullable<ReturnType<typeof proposalView>>;
export function proposalCurrent(p: Proposal | null, s: BoundSession) {
  return (
    !!p &&
    p.current &&
    s.current &&
    p.runId === s.binding.runId &&
    p.source === s.binding.sourceSha256 &&
    p.lineage === s.binding.lineageSha256 &&
    p.plan === s.binding.planSha256
  );
}
export function grantRoot(
  raw: unknown,
  s: BoundSession,
  expectedId?: string,
  expectedPaths?: readonly string[],
) {
  const r = record(raw),
    grantId = id(r.grantId),
    paths = rows(r.allowedPaths, 3, sourcePath);
  distinct(paths);
  if (
    !paths.length ||
    r.sessionId !== s.id ||
    safeInteger(r.sessionRevision, 1) !== s.revision ||
    r.sessionBindingSha256 !== s.bindingSha256 ||
    (expectedId !== undefined && grantId !== expectedId) ||
    (expectedPaths !== undefined &&
      JSON.stringify([...paths].sort()) !== JSON.stringify([...expectedPaths].sort()))
  )
    throw Error('Grant does not match current scope');
  exactSource(r.source, s.binding);
  return { id: grantId, paths };
}
export function grantPreview(
  raw: A['DelegatedRepairGrantPreview'],
  s: BoundSession,
  grantId: string,
  paths: readonly string[],
) {
  grantRoot(raw.binding, s, grantId, paths);
  if (safeInteger(raw.binding.maxCycles, 1) !== 1)
    throw Error('Grant must authorize only one cycle');
  return digest(raw.bindingSha256);
}
export function lineagePreview(
  raw: A['LineageRepairPreview'],
  s: BoundSession,
  request: A['LineageRepairRequest'],
) {
  const a = raw.approval;
  grantRoot(a.scope.root, s, id(request.authorizationId), request.paths ?? []);
  if (
    a.proposalId !== request.proposalId ||
    a.proposalSha256 !== request.proposalSha256 ||
    a.triageSha256 !== request.triageSha256 ||
    safeInteger(a.triageRevision) !== safeInteger(request.triageRevision) ||
    safeInteger(a.scope.maxAdmissions, 1) !== safeInteger(request.maxAdmissions, 1) ||
    (a.scope.allowInScopeAdditionalConcerns ?? false) !==
      (request.allowInScopeAdditionalConcerns ?? false)
  )
    throw Error('Lineage preview changed');
  return digest(raw.approvalSha256);
}
export function repairAdmission(
  s: BoundSession,
  p: Proposal,
  d: Decision,
  messages: readonly Message[],
  grantId: string,
  hash: string,
  paths: readonly string[],
  allowed: readonly string[],
  lineage: boolean,
): A['DelegatedRepairRequest'] {
  const msg = decisionMessage(d, s, messages);
  if (
    !proposalCurrent(p, s) ||
    p.state !== 'Classified' ||
    msg?.kind !== 'RepairRequested' ||
    msg.to !== 'SoftwareEngineer' ||
    !paths.length ||
    paths.length > 3 ||
    new Set(paths).size !== paths.length ||
    paths.some((path) => !p.paths.includes(path) || !allowed.includes(path))
  )
    throw Error('Repair request not grounded in exact current decision and grant');
  return {
    grantId: id(grantId),
    grantSha256: digest(hash),
    decisionId: d.id,
    proposalId: p.id,
    proposalSha256: p.hash,
    triageSha256: p.triage,
    triageRevision: p.revision,
    paths: [...paths],
    lineage,
  };
}
export function sessionEligible(s: BoundSession, run: Run | null, p: Policy | null) {
  return (
    s.current &&
    !!run &&
    run.run.state === 'Generated' &&
    run.run.id === s.binding.runId &&
    run.run.planSha256 === s.binding.planSha256 &&
    !!p &&
    p.current &&
    p.status === 'Approved' &&
    p.revision === s.binding.policyRevision &&
    p.policySha256 === s.binding.policySha256
  );
}
