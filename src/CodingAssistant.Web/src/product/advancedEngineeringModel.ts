import { record, text } from './planningModel.ts';
import { safeInteger } from './model.ts';
import {
  digest,
  id,
  flag,
  date,
  nullable,
  rows,
  distinct,
  sourcePath,
  noExecution,
  policyCurrent,
  type Policy,
} from './engineeringModel.ts';
import type { Plan } from './planningModel.ts';

export function workGraph(raw: unknown, planHash?: string) {
  const r = record(raw),
    planSha256 = digest(r.planSha256),
    sourceSha256 = digest(r.sourceSha256);
  if (planHash !== undefined && planSha256 !== planHash) throw Error('Wrong approved plan');
  const packages = rows(r.packages, 8, (x) => {
    const v = record(x),
      packageId = text(v.id, 80);
    const mandatoryDependencies = rows(v.mandatoryDependencies, 7, (x) => text(x, 80));
    const optionalDependencies = rows(v.optionalDependencies, 7, (x) => text(x, 80));
    distinct([...mandatoryDependencies, ...optionalDependencies]);
    if (
      mandatoryDependencies.length + optionalDependencies.length > 7 ||
      [...mandatoryDependencies, ...optionalDependencies].includes(packageId)
    )
      throw Error('Invalid graph dependency');
    return {
      id: packageId,
      priority: safeInteger(v.priority),
      mandatoryDependencies,
      optionalDependencies,
      scope: nullable(v.scope, (x) => {
        const paths = rows(x, 12, sourcePath);
        distinct(paths);
        return paths;
      }),
      completed: flag(v.completed),
      suspended: flag(v.suspended),
    };
  });
  distinct(packages.map((p) => p.id));
  const known = new Map(packages.map((p) => [p.id, p]));
  function check(id: string, ancestors: Set<string>) {
    if (ancestors.has(id)) throw Error('Cyclic operational graph');
    const p = known.get(id);
    if (!p) throw Error('Unknown operational package');
    for (const d of [...p.mandatoryDependencies, ...p.optionalDependencies])
      check(d, new Set([...ancestors, id]));
  }
  for (const p of packages) check(p.id, new Set());
  return { revision: safeInteger(r.revision), planSha256, sourceSha256, packages };
}
export type WorkGraph = ReturnType<typeof workGraph>;
export function graphRequest(graph: WorkGraph, p: Policy | null, plan: Plan | null) {
  if (
    !p ||
    !plan ||
    !policyCurrent(p, plan) ||
    p.status !== 'Approved' ||
    !p.operations.includes('ScheduleWork') ||
    graph.planSha256 !== plan.planSha256 ||
    graph.packages.length !== plan.outline.tasks.length ||
    graph.packages.some((pkg) => {
      const item = plan.outline.tasks.find((t) => t.id === pkg.id);
      return (
        !item ||
        item.dependsOn.length !== pkg.mandatoryDependencies.length ||
        item.dependsOn.some((d) => !pkg.mandatoryDependencies.includes(d))
      );
    })
  )
    throw Error(
      'Operational graph is not bound to a current ScheduleWork policy and immutable approved plan',
    );
  return {
    expectedPlanSha256: graph.planSha256,
    expectedSourceSha256: graph.sourceSha256,
    policyRevision: p.revision,
    policySha256: p.policySha256,
  };
}

export function teamAuthorization(raw: unknown, project: string) {
  const v = record(record(raw).authorization);
  if (v.projectId !== project) throw Error('Wrong team authorization project');
  noExecution(v, [
    'combinedPlanAndRepairApproval',
    'sourceWriteAuthorized',
    'executionEnabled',
    'verified',
  ]);
  const policy = nullable(v.policy, (x) => {
    const p = record(x);
    return {
      revision: safeInteger(p.revision, 1),
      policySha256: digest(p.policySha256),
      planSha256: digest(p.planSha256),
      status: text(p.status, 80),
      current: flag(p.current),
      operations: rows(p.operations, 6, (x) => text(x, 40)),
      approvedUtc: nullable(p.approvedUtc, date),
    };
  });
  const session = nullable(v.session, (x) => {
    const s = record(x);
    noExecution(s, ['repairAuthorized', 'executionEnabled', 'verified']);
    if (record(record(s.binding).projectId).value !== project)
      throw Error('Wrong collaboration binding');
    return {
      id: id(s.id),
      revision: safeInteger(s.revision, 1),
      bindingSha256: digest(s.bindingSha256),
      current: flag(s.current),
      state: text(s.state, 80),
    };
  });
  const authorizations = rows(v.authorizations, 1000, (x) => {
    const a = record(x),
      max = safeInteger(a.maxAdmissions, 1),
      consumed = safeInteger(a.consumedAdmissions);
    if (consumed > max) throw Error('Invalid authorization budget');
    return {
      id: id(a.id),
      kind: text(a.kind, 80),
      sessionId: id(a.sessionId),
      bindingSha256: digest(a.bindingSha256),
      revision: safeInteger(a.revision, 1),
      maxAdmissions: max,
      consumedAdmissions: consumed,
      paths: rows(a.paths, 3, sourcePath),
      allowInScopeAdditionalConcerns: flag(a.allowInScopeAdditionalConcerns),
      approvedUtc: date(a.approvedUtc),
      revokedUtc: nullable(a.revokedUtc, date),
    };
  });
  distinct(authorizations.map((a) => a.id));
  return {
    approvedPlanSha256: nullable(v.approvedPlanSha256, digest),
    policy,
    session,
    authorizations,
  };
}
