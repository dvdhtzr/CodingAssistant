import { record, text } from './planningModel.ts';
import { safeInteger } from './model.ts';
import {
  id,
  digest,
  flag,
  rows,
  nullable,
  noExecution,
  sourcePath,
  distinct,
  type Delivery,
  type Run,
  sameSource,
} from './engineeringModel.ts';
import type { JourneyState } from './journeyModel.ts';

export type ReviewKind = 'lead' | 'qa';
export const verificationLabels: Readonly<Record<string, string>> = {
  buildStatus: 'Build',
  functionalStatus: 'Functional checks',
  runtimeProfileId: 'Runtime profile',
  runtimeQualificationStatus: 'Runtime qualification',
  stage: 'Evidence stage',
  staticReviewStatus: 'Static review',
};
export function evidenceLabel(value: unknown): string {
  return String(value ?? 'Unavailable')
    .replaceAll('_', ' ')
    .toLowerCase()
    .replace(/(^|\s)\S/g, (c) => c.toUpperCase());
}
export type Review = {
  id: string;
  runId: string;
  projectId: string;
  planSha256: string;
  sourceSha256: string;
  lineageSha256: string;
  bindingSha256: string;
  model: string;
  modelDigest: string;
  state: string;
  disposition: string;
  errorCode: string | null;
  current: boolean;
  reports: {
    path: string;
    sourceSha256: string;
    leaseId: string;
    responseSha256: string;
    summary: string;
    findings: {
      severity: string;
      description: string;
      evidence: string;
      recommendation: string;
      verification: string | null;
    }[];
    notes: string[];
  }[];
  criteria: {
    id: string;
    requirement: string;
    workItemId: string;
    staticStatus: string;
    verificationStatus: string | null;
    concernCount: number;
    indicators: string[];
  }[];
};
function strings(v: unknown, max = 1000) {
  return rows(v, max, (x) => text(x, 8000));
}
export function reviewView(
  raw: unknown,
  project: string,
  kind: ReviewKind,
  expected?: string,
): Review {
  const r = record(raw),
    rid = id(r.id);
  if (r.projectId !== project || (expected !== undefined && rid !== expected))
    throw Error('Wrong review identity');
  noExecution(r, ['executionEnabled', 'verified']);
  const state = text(r.state, 50);
  if (!['Running', 'Reviewed', 'Failed', 'Interrupted', 'Cancelled'].includes(state))
    throw Error('Unknown review state');
  const reports = rows(r.reports, 12, (v) => {
    const f = record(v),
      a = record(f.assessment);
    if (a.verified !== false) throw Error('Review cannot verify runtime');
    const findings = rows(a.findings, 100, (v) => {
      const d = record(v);
      return kind === 'lead'
        ? {
            severity: text(d.severity, 40),
            description:
              text(d.category, 100) +
              ' · line ' +
              safeInteger(d.line, 1) +
              ': ' +
              text(d.impact, 4000),
            evidence: text(d.evidence, 4000),
            recommendation: text(d.resolution, 4000),
            verification: text(d.verification, 4000),
          }
        : {
            severity: text(d.severity, 40),
            description:
              text(d.requirement, 4000) + (d.criterionId ? ' · ' + text(d.criterionId, 120) : ''),
            evidence:
              text(d.evidence, 4000) + (d.sourceExcerpt ? '\n' + text(d.sourceExcerpt, 16000) : ''),
            recommendation: text(d.recommendation, 4000),
            verification: null,
          };
    });
    const notes =
      kind === 'qa'
        ? [
            ...strings(a.manualChecks),
            ...rows(a.implementationEvidence, 100, (v) => {
              const e = record(v);
              return (
                'Criterion ' +
                text(e.criterionId, 120) +
                ': ' +
                text(e.explanation, 4000) +
                '\n' +
                text(e.sourceExcerpt, 16000)
              );
            }),
            ...rows(a.crossFileObservations, 100, (v) => {
              const e = record(v);
              return (
                text(e.criterionId, 120) +
                ' · ' +
                sourcePath(e.causePath) +
                ': ' +
                text(e.explanation, 4000) +
                '\n' +
                text(e.causeExcerpt, 16000)
              );
            }),
          ]
        : ['Disposition: ' + text(a.disposition, 80)];
    return {
      path: sourcePath(f.path),
      sourceSha256: digest(f.sourceSha256),
      leaseId: id(f.leaseId),
      responseSha256: digest(f.responseSha256),
      summary: text(a.summary, 8000),
      findings,
      notes,
    };
  });
  distinct(reports.map((f) => f.path.toLowerCase()));
  const criteria =
    kind === 'qa'
      ? rows(r.criteria, 1000, (v) => {
          const c = record(v),
            q = record(c.criterion);
          return {
            id: text(q.id, 120),
            requirement: text(q.requirement, 4000),
            workItemId: text(q.workItemId, 80),
            staticStatus: text(c.staticStatus, 80),
            verificationStatus:
              c.verificationStatus == null ? null : text(c.verificationStatus, 80),
            concernCount: safeInteger(c.concernCount),
            indicators: rows(c.implementationIndicators, 100, (v) => {
              const i = record(v);
              return (
                sourcePath(i.path) +
                ' · ' +
                digest(i.sourceSha256) +
                '\n' +
                text(i.explanation, 4000) +
                '\n' +
                text(i.sourceExcerpt, 16000)
              );
            }),
          };
        })
      : [];
  return {
    id: rid,
    projectId: project,
    runId: id(r.runId),
    planSha256: digest(r.planSha256),
    sourceSha256: digest(r.sourceSha256),
    lineageSha256: digest(r.lineageSha256),
    bindingSha256: digest(r.bindingSha256),
    model: text(r.model, 200),
    modelDigest: digest(r.modelDigest),
    current: flag(r.current),
    state,
    disposition: text(r.disposition, 100),
    errorCode: nullable(r.errorCode, (x) => text(x, 120)),
    reports,
    criteria,
  };
}
export function currentReview(r: Review | null, run: Run | null, d: Delivery | null): boolean {
  return (
    !!r &&
    !!d &&
    !!run &&
    sameSource(run, d) &&
    d.currentSource &&
    r.current &&
    r.runId === run.run.id &&
    r.sourceSha256 === d.sourceSha256 &&
    r.lineageSha256 === d.lineageSha256 &&
    r.planSha256 === run.run.planSha256 &&
    r.reports.every((f) => run.files.some((s) => s.path === f.path && s.sha256 === f.sourceSha256))
  );
}
export function readiness(raw: unknown, runId: string, staticWeb = false) {
  const v = record(raw);
  if (v.runId !== runId || (!staticWeb && v.executionAvailable !== false))
    throw Error('Invalid readiness evidence');
  return {
    status: text(v.status, 100),
    verificationStatus: text(v.verificationStatus, 100),
    sourceSha256: nullable(v.sourceSha256, digest),
    findings: rows(v.findings, 1000, (x) => {
      const f = record(x);
      return {
        code: text(f.code, 120),
        severity: text(f.severity, 40),
        path: text(f.path, 140),
        detail: text(f.detail, 8000),
      };
    }),
  };
}
export function verificationScope(raw: unknown, runId: string) {
  const v = record(raw);
  if (v.engineeringRunId !== runId || v.executionEnabled !== false)
    throw Error('Invalid verification scope');
  return {
    status: text(v.status, 100),
    verificationStatus: text(v.verificationStatus, 100),
    sourceFingerprint: nullable(v.sourceFingerprint, digest),
    scopeSha256: nullable(v.scopeSha256, digest),
    lineageSha256: nullable(v.lineageSha256, digest),
    reviewBindingSha256: nullable(v.reviewBindingSha256, digest),
    blockers: strings(v.blockers),
  };
}
export function deliveryDetails(raw: unknown, project: string) {
  const v = record(raw);
  if (v.projectId !== project) throw Error('Wrong delivery project');
  const reviews =
    v.independentReviews == null
      ? []
      : rows(v.independentReviews, 2, (x) => {
          const r = record(x);
          return {
            role: text(r.role, 80),
            reviewId: id(r.reviewId),
            runId: id(r.runId),
            sourceSha256: digest(r.sourceSha256),
            lineageSha256: digest(r.lineageSha256),
            bindingSha256: digest(r.bindingSha256),
            model: text(r.model, 200),
            state: text(r.state, 80),
            current: flag(r.current),
            findings: safeInteger(r.findings),
            blockingFindings: safeInteger(r.blockingFindings),
            acceptedReports: safeInteger(r.acceptedReports),
          };
        });
  const smoke = rows(v.smoke, 1000, (x) => {
    const s = record(x);
    return {
      id: id(s.id),
      runId: id(s.runId),
      sourceSha256: digest(s.sourceSha256),
      state: text(s.state, 80),
      status: nullable(s.status, (x) => text(x, 100)),
      current: flag(s.current),
      cleanupConfirmed: flag(s.cleanupConfirmed),
    };
  });
  const lineage = v.repairLineage == null ? null : record(v.repairLineage);
  const repair = lineage
    ? {
        authorizationId: id(lineage.authorizationId),
        approvalSha256: digest(lineage.approvalSha256),
        state: text(lineage.state, 80),
        current: flag(lineage.current),
        consumedAdmissions: safeInteger(lineage.consumedAdmissions),
        remainingAdmissions: safeInteger(lineage.remainingAdmissions),
        openConcerns: safeInteger(lineage.openConcerns),
        reason: nullable(lineage.reason, (x) => text(x, 1000)),
        repairs: rows(lineage.repairs, 1000, (x) => {
          const r = record(x);
          return {
            jobId: id(r.jobId),
            parentRunId: id(r.parentRunId),
            childRunId: id(r.childRunId),
            bindingSha256: digest(r.bindingSha256),
            strategy: text(r.strategy, 80),
            jobState: text(r.jobState, 80),
            recheckJobId: nullable(r.recheckJobId, id),
            recheckState: nullable(r.recheckState, (x) => text(x, 80)),
            recheckVerdictsSha256: nullable(r.recheckVerdictsSha256, digest),
          };
        }),
      }
    : null;
  const b = v.behavioralReview == null ? null : record(v.behavioralReview);
  if (b) noExecution(b, ['executionEnabled', 'verified', 'runtimeQualified']);
  const behavioral = b
    ? {
        id: id(b.id),
        bindingSha256: digest(b.bindingSha256),
        current: flag(b.current),
        state: text(b.state, 80),
        jobState: text(b.jobState, 80),
        receipts: rows(b.receipts, 1000, (x) => {
          const r = record(x);
          return {
            criterionId: text(r.criterionId, 120),
            leaseId: id(r.leaseId),
            responseSha256: digest(r.responseSha256),
            rationaleSha256: digest(r.rationaleSha256),
            verdict: text(r.verdict, 80),
          };
        }),
      }
    : null;
  const cov = v.behavioralCoverage == null ? null : record(v.behavioralCoverage);
  if (cov) noExecution(cov, ['executionEnabled', 'productAccepted', 'runtimeQualified']);
  const coverage = cov
    ? {
        current: flag(cov.matchesCurrentSavedEvidence),
        driverRevalidated: flag(cov.driverRevalidated),
        authority:
          record(cov.authority).authoritySha256 == null
            ? null
            : digest(record(cov.authority).authoritySha256),
      }
    : null;
  const prep = v.acceptancePreparation == null ? null : record(v.acceptancePreparation);
  if (prep) noExecution(prep, ['productAcceptanceAvailable', 'runtimeResultsAccepted']);
  const preparation = prep
    ? {
        cleanupPending: flag(prep.nativeCleanupPending),
        required: strings(prep.requiredEvidence),
        nativePlan:
          prep.nativePlan == null
            ? null
            : (() => {
                const n = record(prep.nativePlan);
                return {
                  reviewId: id(n.reviewId),
                  reviewSha256: digest(n.reviewSha256),
                  reviewState: text(n.reviewState, 80),
                  proposalId: nullable(n.proposalId, id),
                  proposalState: nullable(n.proposalState, (x) => text(x, 80)),
                  matches: flag(n.matchesCurrentSavedSource),
                };
              })(),
      }
    : null;
  return { reviews, smoke, repair, behavioral, coverage, preparation };
}

/** Why a review stopped, in words. The saved code stays visible next to it. */
export function failureText(code: string | null): string {
  if (code === 'LOCAL_MODEL_NOT_LOADED')
    return 'The local model could not be loaded, which usually means too little memory was free. Close other programs, or unload another model, and start the review again.';
  if (code === 'LOCAL_MODEL_UNAVAILABLE')
    return 'CodingAssistant did not get a complete answer from the local model.';
  if (code === 'MODEL_OUTPUT_REJECTED')
    return "The local model's answers did not pass CodingAssistant's checks.";
  if (code === 'MODEL_OUTPUT_ABORTED')
    return 'The local model kept repeating itself, so Ollama stopped the answer.';
  if (code === 'MODEL_OUTPUT_TRUNCATED')
    return "The local model's answer was cut off because it became too long.";
  if (code === 'MODEL_THINKING_ONLY')
    return 'The local model used its whole answer for thinking and gave no result.';
  return 'It stopped before it finished.';
}

export type QualityStep = {
  title: string;
  body: string;
  /** What the step card offers. */
  target:
    | ReviewKind
    | 'decide'
    | 'repair'
    | 'check'
    | 'recovery'
    | 'source'
    | 'evidence'
    | 'engineering'
    | 'refresh'
    | null;
};
/** The one thing to do now, in words. It describes the derived journey and admits nothing. */
export function qualityStep(
  journey: JourneyState,
  reviews: Readonly<Record<ReviewKind, Review | null>>,
): QualityStep {
  const kind: ReviewKind = journey.role === 'QA Engineer' ? 'qa' : 'lead';
  const name = kind === 'lead' ? 'Lead' : 'QA';
  const round = journey.round ? journey.round + ' ' : '';
  if (journey.status === 'waiting')
    return { title: 'Reading saved state', body: journey.reason, target: null };
  if (journey.action === 'refresh')
    return { title: 'Refresh the saved state', body: journey.reason, target: 'refresh' };
  if (journey.stage === 'recovery' && ['running', 'queued'].includes(journey.status))
    return journey.role === 'Software Engineer'
      ? {
          title: 'The repair is running',
          body: 'The Software Engineer is rewriting the files you approved. This can take several minutes. This page updates by itself.',
          target: null,
        }
      : {
          title: 'The check is running',
          body: 'A separate check is reading the repaired code. It changes nothing. This page updates by itself.',
          target: null,
        };
  if (journey.status === 'running' || journey.status === 'queued')
    return {
      title:
        reviews[kind]?.state === 'Running' ? `The ${name} review is running` : 'Work in progress',
      body: journey.reason + ' This page updates by itself.',
      target: null,
    };
  switch (journey.action) {
    case 'start-lead-review':
    case 'start-qa-review':
      return {
        title: `Start the ${name} review`,
        body:
          round +
          (kind === 'lead'
            ? 'A local model reads the saved source and lists any problems it sees.'
            : 'A local model checks the saved source against the approved acceptance criteria.') +
          ' It does not change or run the code.',
        target: kind,
      };
    case 'inspect-review':
      return {
        title: `Run the ${name} review again`,
        body:
          round +
          (journey.status === 'failed'
            ? 'The last attempt failed. ' + failureText(reviews[kind]?.errorCode ?? null)
            : 'The last attempt was stopped.') +
          ' There is no result for this source yet, and nothing retries by itself.',
        target: kind,
      };
    case 'prepare-finding-proposal':
    case 'review-triage':
      return {
        title: 'Which findings should be fixed?',
        body:
          round +
          'The local models can be wrong, so decide on each finding. Nothing is saved until you press Save decisions.',
        target: 'decide',
      };
    case 'review-repair':
      return {
        title: 'Approve this repair?',
        body: round + 'Your decisions are saved. Nothing changes in the code until you approve.',
        target: 'repair',
      };
    case 'review-recheck':
      return {
        title: 'The repair is saved. Check it now?',
        body: 'A separate check reads the repaired code and says for each finding whether it is really fixed. It changes nothing.',
        target: 'check',
      };
    case 'inspect-recovery':
      // The cycle has two ends. This is one of them, and it is named.
      return {
        title:
          journey.status === 'stopped'
            ? 'Stopped'
            : journey.status === 'failed'
              ? /recheck/i.test(journey.reason)
                ? 'The check did not finish'
                : 'The repair did not finish'
              : 'Some findings need another look',
        body: journey.reason,
        target: 'recovery',
      };
    case 'inspect-delivery':
      return journey.status === 'source-only-complete'
        ? {
            title: 'Done · both reviews are finished',
            body: 'Both reviews are for the source you have now, and nothing you accepted as real is still open. You can read or download the source. It has not been built or run, so it is not verified.',
            target: 'source',
          }
        : { title: 'Look at what is still missing', body: journey.reason, target: 'evidence' };
  }
  if (journey.destination === 'quality' || !journey.action)
    return { title: 'No action needed here', body: journey.reason, target: null };
  return { title: 'Nothing to review yet', body: journey.reason, target: 'engineering' };
}
