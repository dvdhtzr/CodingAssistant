import type { JourneyState } from './journeyModel.ts';
import type { Review, ReviewKind } from './qualityModel.ts';
import type { Proposal } from './repairReadback';
import { policyCurrent, type Policy } from './engineeringModel.ts';
import type { Plan } from './planningModel.ts';
import type { Step } from './NextStep';

// The owner's path from finished code to finished repair, in four steps. This file only describes
// saved evidence and checks a draft; it admits nothing.
export const flowNames = ['Review', 'Decide', 'Repair', 'Check'] as const;
export type FlowStage = 'review' | 'decide' | 'repair' | 'check' | 'done';

export function flowStage(journey: JourneyState): FlowStage | null {
  if (journey.status === 'source-only-complete') return 'done';
  switch (journey.action) {
    case 'start-lead-review':
    case 'start-qa-review':
    case 'inspect-review':
      return 'review';
    case 'prepare-finding-proposal':
    case 'review-triage':
      return 'decide';
    case 'review-repair':
      return 'repair';
    case 'review-recheck':
      return 'check';
    case 'inspect-recovery':
      return journey.status === 'blocked'
        ? 'decide'
        : journey.role === 'Technical Lead'
          ? 'check'
          : 'repair';
  }
  if (journey.status === 'running' || journey.status === 'queued') {
    if (journey.stage === 'review') return 'review';
    if (journey.stage === 'recovery')
      return journey.role === 'Software Engineer' ? 'repair' : 'check';
    if (journey.role === 'Technical Lead') return 'decide';
  }
  return null;
}
export function flowSteps(stage: FlowStage | null, repaired: boolean): Step[] {
  const now = stage === null ? -1 : ['review', 'decide', 'repair', 'check'].indexOf(stage);
  return flowNames.map((name, i) => ({
    name,
    state:
      stage === 'done'
        ? i === 0 || repaired
          ? 'Finished'
          : 'Not needed'
        : i === now
          ? 'Now'
          : i < now
            ? 'Finished'
            : 'Later',
  }));
}

export const choices = [
  {
    key: 'fix',
    label: 'Fix it',
    classification: 'ImplementationDefect',
    reason: 'I agree with this finding and want it fixed.',
  },
  {
    key: 'fine',
    label: 'Not a problem',
    classification: 'NonBlockingImprovement',
    reason: 'I looked at this and it is not a problem.',
  },
  {
    key: 'unsure',
    label: 'Not sure',
    classification: 'NeedsVerification',
    reason: 'I am not sure about this and want it checked.',
  },
] as const;
export type Choice = (typeof choices)[number]['key'];
export type Pick = { choice: Choice; reason: string };
export function choiceLabel(classification: string): string {
  const own = choices.find((c) => c.classification === classification);
  if (own) return own.label;
  if (classification === 'SpecificationAmbiguity') return 'The specification is unclear';
  if (classification === 'PlanChangeRequired') return 'The plan must change';
  return classification;
}

export type FindingRow = {
  key: string;
  path: string;
  index: number;
  severity: string;
  title: string;
  where: string;
  evidence: string;
  recommendation: string;
  decision: { classification: string; rationale: string } | null;
};
/** The first sentence, for a heading. The full text must stand near it. */
export const firstSentence = (text: string) =>
  /^.{20,}?[.!?](?=\s+["'`(]?[A-Z])/s.exec(text)?.[0] ?? text;
export const findingKey = (f: { path: string; index: number }) => f.path + ':' + f.index;
/** The findings of one review, with what the owner already saved about them. */
export function findingRows(review: Review | null, plan: Proposal | null): FindingRow[] {
  if (!review) return [];
  const saved = plan?.reviewId === review.id ? plan : null;
  return review.reports.flatMap((report) =>
    report.findings.map((f, index) => {
      const lead = /^[^·]{1,100} · line (\d+): ([\s\S]+)$/.exec(f.description);
      const at = { path: report.path, index };
      return {
        key: findingKey(at),
        ...at,
        severity: f.severity,
        title: lead ? lead[2] : f.description,
        where: report.path + (lead ? ', line ' + lead[1] : ''),
        evidence: f.evidence,
        recommendation: f.recommendation,
        decision: saved?.decisions.find((d) => findingKey(d) === findingKey(at)) ?? null,
      };
    }),
  );
}
export const reasonProblem = (reason: string): string | null =>
  reason.trim().length < 12
    ? 'A reason needs at least 12 characters.'
    : reason.trim().length > 500
      ? 'A reason can have at most 500 characters.'
      : null;
/** How far a draft is. Only a complete one can be saved, because the Host needs every answer. */
export function draftStatus(rows: readonly FindingRow[], picks: Readonly<Record<string, Pick>>) {
  const open = rows.filter((r) => !r.decision);
  const chosen = open.filter((r) => picks[r.key]);
  const problem =
    chosen.map((r) => reasonProblem(picks[r.key].reason)).find((p) => p !== null) ?? null;
  return {
    total: rows.length,
    decided: rows.length - open.length + chosen.length,
    problem,
    complete: open.length > 0 && chosen.length === open.length && !problem,
  };
}
export const planUndecided = (p: Proposal) => p.decisions.length < p.findings.length;
export const planKind = (p: Proposal): ReviewKind => (p.origin === 'QaEngineer' ? 'qa' : 'lead');
/** The list to show first: the owner's unfinished one, then the most serious undecided one. */
export function firstUndecided(
  reviews: Readonly<Record<ReviewKind, Review | null>>,
  plans: readonly Proposal[],
): ReviewKind {
  const rank = (kind: ReviewKind) => {
    const plan = plans.find((p) => p.reviewId === reviews[kind]?.id) ?? null;
    const open = findingRows(reviews[kind], plan).filter((r) => !r.decision);
    if (!open.length) return 0;
    if (plan) return 3;
    return open.some((r) => ['Major', 'Critical'].includes(r.severity)) ? 2 : 1;
  };
  return rank('qa') > rank('lead') ? 'qa' : 'lead';
}

/** What asking the Technical Lead needs. It never includes writing code or requesting a repair. */
export const questionOperations = [
  'SendMessage',
  'ScheduleWork',
  'ReviewCode',
  'ReviewAcceptance',
] as const;
/** A permission for this plan with exactly these operations, no more and no fewer. */
export function exactPolicy(
  p: Policy | null,
  plan: Plan | null,
  operations: readonly string[],
): boolean {
  return (
    policyCurrent(p, plan) &&
    p!.operations.length === operations.length &&
    operations.every((o) => p!.operations.includes(o))
  );
}
export function questionAllowed(p: Policy | null, plan: Plan | null): boolean {
  return (
    policyCurrent(p, plan) &&
    p!.status === 'Approved' &&
    questionOperations.every((o) => p!.operations.includes(o))
  );
}
export function adviceTitle(kind: string): string {
  const words: Record<string, string> = {
    BlockerRaised: 'The Technical Lead says this needs your decision.',
    ReviewRequested: 'The Technical Lead suggests another review.',
    RepairRequested: 'The Technical Lead suggests a repair.',
    Recommendation: 'The Technical Lead has a recommendation.',
    ClarificationRequested: 'The Technical Lead has a question.',
    CompletionRequested: 'The Technical Lead sees nothing left to do.',
  };
  return words[kind] ?? 'The Technical Lead answered.';
}

/** A refusal in words. The code stays visible, because it is what the saved history shows. */
export function refusal(message: string): string {
  const words: Record<string, string> = {
    BUILD_BUSY: 'Other work is still running for this project. Wait until it ends.',
    BUSY: 'An approved coordination controls this work. Stop it first, under Team.',
    STALE_REVISION: 'Something changed since this page was read. Look at it again.',
    SOURCE_CHANGED: 'The code changed since this page was read. Look at it again.',
    STALE_SOURCE_RUN: 'The code changed since these findings. It needs a new review.',
  };
  return words[message]
    ? words[message] + ' (' + message + ')'
    : /^[A-Z][A-Z0-9_]+$/.test(message)
      ? 'The app refused this step (' + message + ').'
      : message;
}
