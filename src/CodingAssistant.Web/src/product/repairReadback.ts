import { type ProductClient, ProductError } from './client';
import { record, text } from './planningModel';
import {
  id,
  digest,
  flag,
  rows,
  nullable,
  distinct,
  date,
  sourcePath,
  noExecution,
} from './engineeringModel';
import { safeInteger } from './model';

export const classifications = [
  'ImplementationDefect',
  'NeedsVerification',
  'SpecificationAmbiguity',
  'PlanChangeRequired',
  'NonBlockingImprovement',
] as const;
export function proposal(raw: unknown, p: string) {
  const r = record(raw),
    snapshot = record(r.snapshot);
  if (snapshot.projectId !== p) throw Error('Wrong proposal project');
  noExecution(r, ['executionEnabled', 'sourceWriteAuthorized']);
  const findings = rows(snapshot.findings, 72, (x) => {
    const f = record(x),
      ref = record(f.reference),
      finding = record(f.finding);
    const path = sourcePath(ref.path);
    if (
      finding.path !== path ||
      finding.fileSha256 !== ref.fileSha256 ||
      ref.reviewId !== snapshot.reviewId
    )
      throw Error('Wrong finding binding');
    return {
      issueId: digest(f.issueId),
      path,
      index: safeInteger(ref.findingIndex),
      severity: text(finding.severity, 40),
      requirement: text(finding.requirement, 4000),
      evidence: text(finding.evidence, 8000),
      recommendation: text(finding.recommendation, 4000),
      fileSha256: digest(ref.fileSha256),
      leaseId: id(ref.leaseId),
      responseSha256: digest(ref.responseSha256),
    };
  });
  distinct(findings.map((f) => f.path + ':' + f.index));
  const decisions = rows(r.decisions, 72, (x) => {
    const d = record(x),
      path = sourcePath(d.path),
      index = safeInteger(d.findingIndex),
      classification = text(d.classification, 80);
    if (
      !classifications.some((c) => c === classification) ||
      !findings.some((f) => f.path === path && f.index === index && f.issueId === d.issueId)
    )
      throw Error('Wrong classification binding');
    return { path, index, classification, rationale: text(d.rationale, 500) };
  });
  distinct(decisions.map((d) => d.path + ':' + d.index));
  const candidatePaths = rows(r.candidatePaths, 12, sourcePath);
  distinct(candidatePaths);
  if (
    candidatePaths.some(
      (p) => !decisions.some((d) => d.path === p && d.classification === 'ImplementationDefect'),
    )
  )
    throw Error('Ungrounded repair path');
  return {
    id: id(r.id),
    proposalSha256: digest(r.proposalSha256),
    triageSha256: digest(r.triageSha256),
    revision: safeInteger(r.revision),
    current: flag(r.current),
    reviewId: id(snapshot.reviewId),
    runId: id(snapshot.runId),
    sourceSha256: digest(snapshot.sourceSha256),
    lineageSha256: digest(snapshot.lineageSha256),
    planSha256: digest(snapshot.planSha256),
    origin: text(snapshot.origin, 80),
    state: text(r.state, 80),
    findings,
    decisions,
    candidatePaths,
  };
}
export type Proposal = ReturnType<typeof proposal>;
export function cycle(raw: unknown, p: string) {
  const r = record(raw);
  if (r.projectId !== p) throw Error('Wrong repair cycle project');
  noExecution(r, ['executionEnabled', 'verified']);
  return {
    id: id(r.id),
    runId: id(r.runId),
    parentRunId: id(r.parentRunId),
    proposalId: id(r.proposalId),
    model: text(r.model, 200),
    paths: rows(r.paths, 3, sourcePath),
    parentSourceSha256: digest(r.parentSourceSha256),
    sourceSha256: digest(r.sourceSha256),
    bindingSha256: digest(r.bindingSha256),
    jobState: text(r.jobState, 80),
    runStatus: text(r.runStatus, 80),
    phase: text(r.phase, 100),
    errorCode: nullable(r.errorCode, (x) => text(x, 120)),
    current: flag(r.current),
    createdUtc: date(r.createdUtc),
    stagedProtocol: r.stagedProtocol == null ? null : text(r.stagedProtocol, 80),
    grantId: r.grantId == null ? null : id(r.grantId),
  };
}
export type Cycle = ReturnType<typeof cycle>;
const readLatestProposal = async (c: ProductClient, p: string, s: AbortSignal) =>
  nullable(record(await c.engineering('V9LatestRepair', p, s)).snapshot, (v) => proposal(v, p));
// The Host returns only the newest list as "latest". The Lead and the QA review each have their own,
// and a decided finding names its list, so an older one that still counts can be found again.
async function readOlderPlans(c: ProductClient, p: string, s: AbortSignal, latestId: string) {
  const page = record(await c.engineering('V9EngineeringIssues', p, s));
  if (page.projectId !== p) throw Error('Wrong issue project');
  const ids = new Set(
    rows(page.issues, 1000, (x) =>
      rows(record(x).triage ?? [], 1000, (x) => {
        const t = record(x);
        return t.current === true ? id(t.proposalId) : null;
      }),
    ).flat(),
  );
  const plans = await Promise.all(
    [...ids]
      .filter((x): x is string => x !== null && x !== latestId)
      .map(async (proposalId) => {
        const plan = proposal(
          await c.engineering('V9RepairProposal', p, s, { path: { proposalId } }),
          p,
        );
        if (plan.id !== proposalId) throw Error('Wrong repair proposal');
        return plan;
      }),
  );
  return plans.filter((x) => x.current);
}
/** Every finding list that counts for the code as it is now, newest first. */
export async function readPlans(c: ProductClient, p: string, s: AbortSignal) {
  const latest = await readLatestProposal(c, p, s);
  if (!latest) return [];
  const older = await readOlderPlans(c, p, s, latest.id);
  return latest.current ? [latest, ...older] : older;
}
/** The list to work on: the newest, unless it is finished with nothing to repair and another is not. */
export async function readProposal(c: ProductClient, p: string, s: AbortSignal) {
  const latest = await readLatestProposal(c, p, s);
  const undecided = (x: Proposal) => x.decisions.length < x.findings.length;
  if (!latest || (latest.current && (undecided(latest) || latest.candidatePaths.length)))
    return latest;
  const older = await readOlderPlans(c, p, s, latest.id);
  return older.find((x) => x.candidatePaths.length) ?? older.find(undecided) ?? latest;
}
export const readCycles = async (c: ProductClient, p: string, s: AbortSignal) =>
  rows(record(await c.engineering('V9RepairCycles', p, s)).cycles, 1000, (v) => cycle(v, p));
export function recheck(raw: unknown, cycleId: string, recheckId?: string) {
  const r = record(raw);
  if (r.cycleId !== cycleId || (recheckId !== undefined && r.id !== recheckId))
    throw Error('Wrong recheck identity');
  return {
    id: id(r.id),
    state: text(r.state, 80),
    findings:
      r.findings === null
        ? null
        : rows(r.findings, 72, (x) => {
            const f = record(x);
            return {
              reviewId: id(f.reviewId),
              index: safeInteger(f.findingIndex),
              path: sourcePath(f.path),
              origin: text(f.origin, 80),
              gate: text(f.gate, 80),
              verdict: text(f.verdict, 80),
              state: text(f.state, 80),
              receipt:
                f.receipt == null
                  ? null
                  : (() => {
                      const r = record(f.receipt);
                      return {
                        leaseId: id(r.leaseId),
                        model: text(r.model, 200),
                        modelDigest: digest(r.modelDigest),
                        proposalSha256: digest(r.proposalSha256),
                        responseSha256: digest(r.responseSha256),
                        rationale: text(r.rationale, 8000),
                      };
                    })(),
              observation:
                f.observation == null
                  ? null
                  : (() => {
                      const o = record(f.observation);
                      return {
                        leaseId: id(o.leaseId),
                        model: text(o.model, 200),
                        modelDigest: digest(o.modelDigest),
                        referenceSha256: digest(o.referenceSha256),
                        responseSha256: digest(o.responseSha256),
                        sourceSha256: digest(o.sourceSha256),
                        childLineageSha256: digest(o.childLineageSha256),
                      };
                    })(),
            };
          }),
  };
}
export async function readRecovery(
  c: ProductClient,
  p: string,
  s: AbortSignal,
  proposalId: string,
) {
  const r = record(await c.engineering('V9RepairRecovery', p, s, { path: { proposalId } })),
    d = record(r.decision);
  const latestRunId = nullable(r.latestRunId, id),
    latestSourceSha256 = nullable(r.latestSourceSha256, digest);
  if ((latestRunId === null) !== (latestSourceSha256 === null))
    throw Error('Incomplete recovery source identity');
  return {
    outcomes: rows(r.outcomes, 1000, (x) => text(x, 80)),
    cycleInFlight: flag(r.cycleInFlight),
    alternateStrategyUsed: flag(r.alternateStrategyUsed),
    action: text(d.action, 80),
    reason: text(d.reason, 100),
    stopped: r.stopped === null ? null : text(record(r.stopped).reason, 100),
    latestRunId,
    latestSourceSha256,
  };
}
export function recoveryRoot(cycles: Cycle[], runId: string | null) {
  if (!runId) return null;
  const current = cycles.filter(
    (c) =>
      c.current &&
      c.runId === runId &&
      c.jobState === 'Succeeded' &&
      c.runStatus === 'Generated' &&
      !c.grantId,
  );
  if (current.length !== 1) return null;
  let root = current[0];
  const seen = new Set<string>();
  for (;;) {
    if (seen.has(root.id) || root.grantId) return null;
    seen.add(root.id);
    const parents = cycles.filter((c) => c.runId === root.parentRunId);
    if (parents.length === 0) return root.proposalId;
    if (parents.length !== 1 || parents[0].jobState !== 'Succeeded') return null;
    root = parents[0];
  }
}
export async function readRecheck(c: ProductClient, p: string, s: AbortSignal, cycleId: string) {
  let latest;
  try {
    latest = recheck(
      await c.engineering('V9LatestRecheck', p, s, { path: { cycleId: cycleId } }),
      cycleId,
    );
  } catch (e) {
    if (e instanceof ProductError && e.status === 404) return null;
    throw e;
  }
  return recheck(
    await c.engineering('V9HistoricalRecheck', p, s, {
      path: { cycleId: cycleId, recheckId: latest.id },
    }),
    cycleId,
    latest.id,
  );
}
