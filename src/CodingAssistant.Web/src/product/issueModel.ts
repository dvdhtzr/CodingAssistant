import { record, text } from './planningModel.ts';
import { safeInteger } from './model.ts';
import {
  id,
  digest,
  rows,
  flag,
  distinct,
  sourcePath,
  nullable,
  noExecution,
  sameSource,
  type Run,
  type Delivery,
} from './engineeringModel.ts';
import type { ProductSchemas as S } from './generated/engineering.generated.ts';

export function issuePage(raw: unknown, p: string, runId: string) {
  const v = record(raw);
  if (v.projectId !== p || v.runId !== runId || v.verified !== false)
    throw Error('Wrong issue page');
  const issues = rows(v.issues, 1000, (x) => {
    const i = record(record(x).issue),
      f = record(i.finding);
    if (i.verified !== false) throw Error('Issue is not runtime verification');
    const path = sourcePath(f.path),
      fileSha256 = digest(f.fileSha256),
      issueId = digest(i.id);
    const references = rows(i.references, 1000, (x) => {
      const r = record(x);
      if (r.path !== path || r.fileSha256 !== fileSha256)
        throw Error('Finding reference does not match source');
      return {
        reviewId: id(r.reviewId),
        path,
        leaseId: id(r.leaseId),
        findingIndex: safeInteger(r.findingIndex),
        responseSha256: digest(r.responseSha256),
        current: flag(r.current),
        latestReview: flag(r.latestReview),
      };
    });
    distinct(references.map((r) => r.reviewId + ':' + r.path + ':' + r.findingIndex));
    const dispositions =
      i.dispositions == null
        ? []
        : rows(i.dispositions, 1000, (x) => {
            const d = record(x);
            if (d.issueId !== issueId) throw Error('Wrong disposition issue');
            return {
              revision: safeInteger(d.revision, 1),
              decision: text(d.decision, 80),
              rationale: text(d.rationale, 1600),
              ownerId: text(d.ownerId, 100),
              referencesSha256: digest(d.referencesSha256),
            };
          });
    distinct(dispositions.map((d) => String(d.revision)));
    // The owner's own classifications. One the Technical Lead made under a grant is not the owner's.
    const triage = rows(record(x).triage ?? [], 1000, (x) => {
      const t = record(x),
        d = record(t.decision);
      if (d.issueId !== issueId || d.path !== path) throw Error('Wrong triage issue');
      return {
        reviewId: id(t.reviewId),
        findingIndex: safeInteger(d.findingIndex),
        classification: text(d.classification, 80),
        byOwner: d.delegated == null,
      };
    });
    return {
      id: issueId,
      state: text(i.state, 80),
      path,
      fileSha256,
      origin: text(f.origin, 80),
      category: text(f.category, 100),
      severity: text(f.severity, 80),
      evidence: text(f.evidence, 8000),
      requirement: text(f.requirement, 4000),
      recommendation: text(f.recommendation, 4000),
      sourceExcerpt: nullable(f.sourceExcerpt, (x) => text(x, 16001)),
      references,
      dispositions,
      triage,
    };
  });
  distinct(issues.map((i) => i.id));
  return {
    runId,
    sourceSha256: nullable(v.sourceSha256, digest),
    planSha256: nullable(v.planSha256, digest),
    currentSource: flag(v.currentSource),
    issues,
  };
}
/** What the owner has said about an issue. A repeat of it in a newer review needs its own answer. */
export function ownerAnswer(issue: Issue): 'rejected' | 'needs-decision' | 'defect' | 'none' {
  if (issue.state === 'Dispositioned') return 'rejected';
  const latest = issue.references.filter((r) => r.latestReview && r.current);
  const answers = (latest.length ? latest : issue.references).map(
    (r) =>
      issue.triage.find(
        (t) => t.byOwner && t.reviewId === r.reviewId && t.findingIndex === r.findingIndex,
      )?.classification,
  );
  if (!answers.length || answers.includes(undefined)) return 'none';
  if (answers.includes('ImplementationDefect')) return 'defect';
  return answers.every((a) => a === 'NonBlockingImprovement') ? 'rejected' : 'needs-decision';
}
export type IssuePage = ReturnType<typeof issuePage>;
export type Issue = IssuePage['issues'][number];
export type Reference = Issue['references'][number];
// The canonical digest covers only five ASCII-safe fields, in the exact ordinal
// reference order and camelCase property order used by IssueDispositionState.
export function canonicalReferences(refs: readonly Reference[]): string {
  const ordinal = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);
  const values = refs.map((r) => ({
    findingIndex: safeInteger(r.findingIndex),
    leaseId: id(r.leaseId),
    path: sourcePath(r.path),
    responseSha256: digest(r.responseSha256),
    reviewId: id(r.reviewId),
  }));
  if (!values.length) throw Error('No retained references');
  values.sort(
    (a, b) =>
      ordinal(a.reviewId, b.reviewId) ||
      ordinal(a.path, b.path) ||
      a.findingIndex - b.findingIndex ||
      ordinal(a.responseSha256, b.responseSha256) ||
      ordinal(a.leaseId, b.leaseId),
  );
  return JSON.stringify(values);
}
export async function referencesDigest(refs: readonly Reference[]): Promise<string> {
  const bytes = new TextEncoder().encode(canonicalReferences(refs));
  const hash = await crypto.subtle.digest('SHA-256', bytes);
  return Array.from(new Uint8Array(hash), (x) => x.toString(16).padStart(2, '0')).join('');
}
export function dispositionBody(
  issue: Issue,
  rationale: string,
): S['RecordIssueDispositionRequest'] {
  const trimmed = rationale.trim();
  if (
    issue.origin !== 'LeadSoftwareEngineer' ||
    !['Architecture', 'Maintainability'].includes(issue.category) ||
    issue.state !== 'Open' ||
    !trimmed ||
    trimmed.length > 1600
  )
    throw Error('Only open static architecture or maintainability findings are dispositionable');
  return {
    expectedRevision: Math.max(0, ...issue.dispositions.map((d) => d.revision)),
    ownerAuthorized: true,
    rationale: trimmed,
  };
}
export async function verificationBody(
  original: Run,
  page: IssuePage,
  issue: Issue,
  current: Run | null,
  delivery: Delivery | null,
): Promise<S['VerifyIssueRequest']> {
  if (
    !current ||
    !delivery ||
    !sameSource(current, delivery) ||
    !delivery.currentSource ||
    !delivery.implementationComplete ||
    original.run.id === current.run.id ||
    page.runId !== original.run.id ||
    original.run.planSha256 !== current.run.planSha256 ||
    page.planSha256 !== original.run.planSha256 ||
    original.run.state !== 'Generated' ||
    current.run.state !== 'Generated' ||
    !['LeadSoftwareEngineer', 'QaEngineer'].includes(issue.origin) ||
    !page.issues.some((i) => i === issue) ||
    !issue.sourceExcerpt ||
    !original.files.some(
      (f) =>
        f.path === issue.path &&
        f.sha256 === issue.fileSha256 &&
        f.content.includes(issue.sourceExcerpt!),
    )
  )
    throw Error('Original issue and current candidate are not exactly bound');
  return {
    issueId: issue.id,
    originalRunId: original.run.id,
    referencesSha256: await referencesDigest(issue.references),
    candidateRunId: current.run.id,
    candidateSourceSha256: digest(delivery.sourceSha256),
    candidateLineageSha256: digest(delivery.lineageSha256),
  };
}
export function verificationView(
  raw: unknown,
  expected: S['VerifyIssueRequest'],
  expectedId?: string,
) {
  const v = record(raw),
    binding = record(v.binding),
    req = record(binding.request),
    jobId = id(v.id);
  if (expectedId !== undefined && jobId !== expectedId) throw Error('Wrong verification job');
  noExecution(v, ['executionEnabled', 'verified', 'sourceWriteAuthorized', 'issueClosed']);
  if (Object.entries(expected).some(([k, x]) => req[k] !== x))
    throw Error('Wrong verification binding');
  const receipt = nullable(v.receipt, (x) => {
    const r = record(x);
    return {
      gate: text(r.gate, 100),
      verdict: text(r.verdict, 80),
      leaseId: nullable(r.leaseId, id),
      responseSha256: nullable(r.responseSha256, digest),
      rationaleSha256: nullable(r.rationaleSha256, digest),
    };
  });
  return {
    id: jobId,
    state: text(v.state, 80),
    current: flag(v.current),
    errorCode: nullable(v.errorCode, (x) => text(x, 120)),
    receipt,
    model: text(binding.model, 200),
    modelDigest: digest(binding.modelDigest),
    gate: text(binding.gate, 100),
    originalSourceSha256: digest(binding.originalSourceSha256),
    originalLineageSha256: digest(binding.originalLineageSha256),
    planSha256: digest(binding.planSha256),
  };
}
