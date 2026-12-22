import type { Activity } from './model.ts';
import { matchingAssignment, type Message, type Run } from './engineeringModel.ts';
import type { Plan, planReadView } from './planningModel.ts';
import type { Review } from './qualityModel.ts';
import type { IssuePage } from './issueModel.ts';
import { recordedWorkflowEdge } from '../observatory/workflow.ts';

export const floorRoles = [
  'ProductOwner',
  'SolutionArchitect',
  'TechnicalLead',
  'SoftwareEngineer',
  'LeadSoftwareEngineer',
  'QaEngineer',
] as const;
export type FloorRole = (typeof floorRoles)[number];
export const hubRole = 'ProductOwner' as const;
export const spokeRoles = floorRoles.filter((role) => role !== hubRole);
export function hubSpokeRoute(from: FloorRole, to: FloorRole): boolean {
  return from === hubRole || to === hubRole;
}
export type FeedFilter = 'All' | 'Team' | 'Engineering' | 'Diagnostics';
export function floorFilter(event: Activity, filter: FeedFilter): boolean {
  if (filter === 'All') return true;
  // ActivityCatalog has four authoritative categories: Team, Engineering,
  // Diagnostics, System. System and unknown categories remain visible in All.
  return event.category === filter;
}
export function floorHandoffs(events: readonly Activity[]) {
  const counts = new Map<number, number>();
  for (const event of events) counts.set(event.sequence, (counts.get(event.sequence) ?? 0) + 1);
  return events
    .flatMap((event) => {
      const edge = recordedWorkflowEdge(event, counts.get(event.sequence) !== 1);
      return edge ? [{ event, edge }] : [];
    })
    .sort((a, b) => a.edge.sequence - b.edge.sequence);
}
// An explicit sender/recipient record, never an inferred adjacency or a dispatch grant.
export function currentMessages(run: Run | null, messages: readonly Message[]): Message[] {
  if (!run) return [];
  return messages.filter(
    (m) =>
      m.runId === run.run.id &&
      m.planSha256 === run.run.planSha256 &&
      run.tasks.some((t) => t.id === m.workItemId),
  );
}
export function recordedRoleTasks(run: Run | null, messages: readonly Message[], role: FloorRole) {
  if (!run) return [];
  return run.tasks.filter((t) => matchingAssignment(t.id, run, messages)?.toAgent === role);
}
export function roleAssignments(run: Run | null, messages: readonly Message[], role: FloorRole) {
  if (!run || run.run.state !== 'Running') return [];
  const bound = currentMessages(run, messages);
  return run.tasks.filter(
    (t) =>
      t.state === 'Running' &&
      bound.filter((m) => m.kind === 'TaskAssignment' && m.workItemId === t.id).at(-1)?.toAgent ===
        role,
  );
}

/** Capture the exact readback selected by the owner. A refresh must never
 * replace its task, files, assignments or plan with a newer revision. */
export function planMatchesRun(run: Run, plan: Plan | null): boolean {
  return (
    !!plan &&
    run.run.projectId === plan.projectId &&
    run.run.planRevision === plan.revision &&
    run.run.planSha256 === plan.planSha256 &&
    run.run.specificationVersion === plan.specificationVersion &&
    run.run.specificationSha256 === plan.specificationSha256 &&
    run.run.architectureSha256 === plan.architectureSha256
  );
}
export function planForRun(run: Run, read: ReturnType<typeof planReadView> | null): Plan | null {
  if (!read) return null;
  if (planMatchesRun(run, read.plan)) return read.plan;
  const matches = read.history.filter((p) => planMatchesRun(run, p));
  return matches.length === 1 ? matches[0] : null;
}
export function captureTask(
  run: Run,
  taskId: string,
  plan: Plan | null,
  assignments: readonly Message[] | null,
  proposals: readonly Message[] | null,
) {
  const task = run.tasks.find((t) => t.id === taskId);
  if (!task) return null;
  const exactPlan = planMatchesRun(run, plan) ? plan : null;
  const item = exactPlan?.outline.tasks.find((t) => t.id === taskId) ?? null;
  return {
    run,
    task,
    item,
    planStatus: exactPlan?.effectiveStatus ?? null,
    assignmentsAvailable: assignments !== null,
    proposalsAvailable: proposals !== null,
    assignment: matchingAssignment(taskId, run, assignments ?? []) ?? null,
    proposals: currentMessages(run, proposals ?? []).filter((m) => m.workItemId === taskId),
    files: run.files.filter((f) => f.lastWorkItemId === taskId),
  };
}
export type TaskInspection = NonNullable<ReturnType<typeof captureTask>>;
export function taskReadbackStatus(selected: TaskInspection, latest: Run | null, fresh: boolean) {
  if (!fresh) return 'Current readback unavailable';
  if (!latest) return 'Not in current run readback';
  return JSON.stringify(selected.run) === JSON.stringify(latest)
    ? 'Matches latest saved run snapshot'
    : 'Historical snapshot — latest saved run differs';
}

export function taskFileMatches(selected: TaskInspection, path: string, sha256: string) {
  return selected.files.some((f) => f.path === path && f.sha256 === sha256);
}
export function taskReview(
  selected: TaskInspection,
  review: Review | null,
  exactWholeSource: boolean,
): Review | null {
  if (
    !review ||
    review.projectId !== selected.run.run.projectId ||
    review.runId !== selected.run.run.id ||
    review.planSha256 !== selected.run.run.planSha256
  )
    return null;
  const reports = review.reports.filter((r) => taskFileMatches(selected, r.path, r.sourceSha256));
  const criteria = exactWholeSource
    ? review.criteria.filter((c) => c.workItemId === selected.task.id)
    : [];
  return reports.length || criteria.length ? { ...review, reports, criteria } : null;
}
export function taskIssues(selected: TaskInspection, page: IssuePage | null) {
  if (
    !page ||
    page.runId !== selected.run.run.id ||
    page.planSha256 !== selected.run.run.planSha256
  )
    return [];
  return page.issues.filter((i) => taskFileMatches(selected, i.path, i.fileSha256));
}
