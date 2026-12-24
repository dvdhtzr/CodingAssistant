import { FlowCanvas, FlowSummary } from './FlowCanvas.tsx';
import { qualityFlow } from './pageFlows.ts';
import { useFloor } from './FloorWorkspace.tsx';
import { SavedFileText } from './SavedFileText';
import type { JourneyState } from './journeyModel';
import { useState, useCallback } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import { readPolicy, readRun } from './Engineering';
import {
  boundRun,
  deliveryView,
  sameSource,
  nullable,
  runView,
  type Run,
  type Delivery,
} from './engineeringModel';
import { record } from './planningModel';
import {
  reviewView,
  currentReview,
  readiness,
  verificationScope,
  deliveryDetails,
  evidenceLabel,
  failureText,
  qualityStep,
  verificationLabels,
  type Review,
  type ReviewKind,
} from './qualityModel';
import { AtlasWorkspace } from './AtlasWorkspace';
import { PublicAtlasImports } from './PublicAtlasImports';
import { RepairWorkspace } from './RepairWorkspace';
import { readCycles, readPlans, readProposal, readRecovery, recoveryRoot } from './repairReadback';
import {
  alternateRoot,
  approveCheck,
  approveRepair,
  askTechnicalLead,
  checkable,
  readAdvice,
  readQuestionTask,
  repairable,
  saveDecisions,
  withdrawPermission,
} from './repairActions';
import {
  findingRows,
  firstUndecided,
  flowStage,
  planKind,
  questionAllowed,
  refusal,
  type Pick,
} from './reviewFlowModel';
import {
  AdviceNote,
  AskPanel,
  DecidePanel,
  FlowSteps,
  RepairPanel,
  reviewName,
} from './ReviewFlow';
import { Options, reveal, type Option } from './NextStep';
import { readPlan } from './Planning';
import { HistoricalIssues } from './IssueWorkspace';
import { WebTests } from './WebTests';

export const readDelivery = async (c: ProductClient, p: string, s: AbortSignal) => {
  const raw = await c.engineering('V9DeliveryEvidence', p, s);
  return { summary: deliveryView(raw, p), details: deliveryDetails(raw, p) };
};
export const readLead = async (c: ProductClient, p: string, s: AbortSignal) =>
  nullable(record(await c.engineering('V9LatestLeadReview', p, s)).snapshot, (v) =>
    reviewView(v, p, 'lead'),
  );
export const readQa = async (c: ProductClient, p: string, s: AbortSignal) =>
  nullable(record(await c.engineering('V9LatestQaReview', p, s)).snapshot, (v) =>
    reviewView(v, p, 'qa'),
  );
function SourceFiles({ run, onBusy }: { run: Run; onBusy: (busy: boolean) => void }) {
  const [path, setPath] = useState('');
  const [error, setError] = useState('');
  const action = useOwnerAction(onBusy, () => {});
  const file = run.files.find((f) => f.path === path) ?? run.files[0];
  async function download() {
    setError('');
    const exact = run.run.id;
    await action
      .run(
        async (signal) => {
          const before = runView(
            await action.client.engineering('V9EngineeringRun', action.projectId, signal, {
              path: { runId: exact },
            }),
            action.projectId,
            exact,
          );
          if (
            before.run.state === 'Running' ||
            before.run.state !== run.run.state ||
            JSON.stringify(before.files) !== JSON.stringify(run.files)
          )
            throw Error('Saved source changed before download');
          const blob = await action.client.sourceArchive(action.projectId, exact, signal);
          const after = runView(
            await action.client.engineering('V9EngineeringRun', action.projectId, signal, {
              path: { runId: exact },
            }),
            action.projectId,
            exact,
          );
          if (
            JSON.stringify(after.files) !== JSON.stringify(before.files) ||
            after.run.state !== before.run.state
          )
            throw Error('Saved source changed during download');
          const url = URL.createObjectURL(blob);
          try {
            const a = document.createElement('a');
            a.href = url;
            a.download =
              'codingassistant-' +
              exact +
              (before.run.state === 'Generated'
                ? '-source-unverified.zip'
                : '-PARTIAL-unverified.zip');
            a.click();
          } finally {
            window.setTimeout(() => URL.revokeObjectURL(url), 1000);
          }
        },
        (s) =>
          action.client.engineering('V9EngineeringRun', action.projectId, s, {
            path: { runId: exact },
          }),
      )
      .then((ok) => {
        if (!ok)
          setError('Source download did not complete. Refresh the exact run before retrying.');
      });
  }
  return (
    <section className="next-step">
      <div className="section-heading">
        <h3>Saved source · {run.files.length} files</h3>
        <button
          disabled={
            !run.files.length || run.run.state === 'Running' || action.busy || action.uncertain
          }
          onClick={() => void download()}
        >
          Download {run.run.state === 'Generated' ? 'source' : 'partial source'} ZIP
        </button>
      </div>
      <p className="muted">
        Read-only saved text. Never rendered as an application. ZIP is unverified; running source is
        not exportable from this screen.
      </p>
      {(error || action.error) && (
        <p role="alert" className="error">
          {error || action.error}
        </p>
      )}
      {action.uncertain && (
        <button
          onClick={() =>
            void action.reconcile((s) =>
              action.client.engineering('V9EngineeringRun', action.projectId, s, {
                path: { runId: run.run.id },
              }),
            )
          }
        >
          Reconcile saved run
        </button>
      )}
      {file ? (
        <div className="source-browser">
          <nav aria-label="Saved files">
            {run.files.map((f) => (
              <button
                key={f.path}
                aria-current={f.path === file.path ? 'page' : undefined}
                onClick={() => setPath(f.path)}
              >
                {f.path}
              </button>
            ))}
          </nav>
          <div>
            <h4>{file.path}</h4>
            <SavedFileText file={file} />
          </div>
        </div>
      ) : (
        <p>No retained source in this run.</p>
      )}
    </section>
  );
}
function ScopeEvidence({ runId }: { runId: string }) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const [ready, preflight, scope] = await Promise.all([
        c.engineering('V9SourceReadiness', p, s, { path: { runId } }),
        c.engineering('V9StaticPreflight', p, s, { path: { runId } }),
        c.engineering('V9VerificationScope', p, s, { path: { runId } }),
      ]);
      return {
        ready: readiness(ready, runId),
        preflight: readiness(preflight, runId, true),
        scope: verificationScope(scope, runId),
      };
    },
    [runId],
  );
  const q = useProjectQuery('scope-evidence:' + runId, read);
  return (
    <section className="next-step">
      <h3>Source readiness and verification scope</h3>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <>
          {[q.value.ready, q.value.preflight].map((r, i) => (
            <article className="planning-card" key={i}>
              <h4>{i === 0 ? 'Project source readiness' : 'Static web preflight'}</h4>
              <p>
                {r.status} · {r.verificationStatus}
              </p>
              <p className="digest">Source: {r.sourceSha256 ?? 'Unavailable'}</p>
              {r.findings.map((f, j) => (
                <p key={j}>
                  {f.severity} · {f.code} · {f.path}: {f.detail}
                </p>
              ))}
            </article>
          ))}
          <article className="planning-card">
            <h4>What the review covers</h4>
            <p>
              {q.value.scope.status} · {q.value.scope.verificationStatus}
            </p>
            <p className="digest">Covered files: {q.value.scope.scopeSha256 ?? 'Unavailable'}</p>
            <p className="digest">
              Source history: {q.value.scope.lineageSha256 ?? 'Not recorded'}
            </p>
            <p className="digest">
              Link to the review: {q.value.scope.reviewBindingSha256 ?? 'Unavailable'}
            </p>
            <ul>
              {q.value.scope.blockers.map((b, i) => (
                <li key={i}>{b}</li>
              ))}
            </ul>
          </article>
        </>
      )}
    </section>
  );
}
export function ReviewDetails({
  review,
  kind,
  current,
}: {
  review: Review;
  kind: ReviewKind;
  current: boolean;
}) {
  const findingCount = review.reports.reduce((total, report) => total + report.findings.length, 0);
  return (
    <article className="planning-card quality-review">
      <h4>
        {kind === 'lead' ? 'Lead Software Engineer' : 'QA Engineer'} · {review.state}
      </h4>
      {review.state === 'Reviewed' ? (
        <>
          <p>
            {evidenceLabel(review.disposition.replace(/([a-z])([A-Z])/g, '$1 $2'))} ·{' '}
            {current ? 'For the source you have now' : 'For an older version of the source'}
          </p>
          <p className="muted">
            {findingCount} finding{findingCount === 1 ? '' : 's'}
            {review.criteria.length > 0 && ` · ${review.criteria.length} QA criteria`}
          </p>
        </>
      ) : review.state === 'Running' ? (
        <p className="muted">Reading the saved source. The findings appear here when it ends.</p>
      ) : (
        <p>
          {review.state === 'Failed' ? failureText(review.errorCode) : 'This review was stopped.'}{' '}
          There is no result for this source.
        </p>
      )}
      {(review.reports.length > 0 || review.criteria.length > 0) && (
        <details>
          <summary>
            {review.state === 'Reviewed'
              ? 'Review findings and evidence'
              : 'Files saved before the review ended'}
          </summary>
          {review.reports.map((r) => (
            <article className="quality-report" key={r.path}>
              <h5>
                {r.path} ·{' '}
                {review.state !== 'Reviewed' && r.findings.length === 0
                  ? 'no findings in this file; the review is not complete'
                  : r.findings.length + ' findings'}
              </h5>
              <p>{r.summary}</p>
              {r.findings.map((f, i) => (
                <article className="task-card" key={i}>
                  <strong>
                    {f.severity} · {f.description}
                  </strong>
                  <pre className="saved-text">{f.evidence}</pre>
                  <p>{f.recommendation}</p>
                  {f.verification && <p>Proposed verification: {f.verification}</p>}
                </article>
              ))}
              {r.notes.map((n, i) => (
                <p className="saved-text" key={i}>
                  {n}
                </p>
              ))}
              <p className="digest">
                File: {r.sourceSha256} · Lease: {r.leaseId} · Response: {r.responseSha256}
              </p>
            </article>
          ))}
          {review.criteria.map((c) => (
            <details key={c.id}>
              <summary>
                {c.id} · {c.staticStatus} · {c.concernCount} concerns
              </summary>
              <p>{c.requirement}</p>
              <p>{c.verificationStatus ?? 'Not verified'}</p>
              {c.indicators.map((i, index) => (
                <pre className="saved-text" key={index}>
                  {i}
                </pre>
              ))}
            </details>
          ))}
        </details>
      )}
      <details>
        <summary>Identifiers for this review</summary>
        {review.errorCode && (
          <p className="muted">
            Saved reason: <code>{review.errorCode}</code>
          </p>
        )}
        <p className="digest">
          Review {review.id} · Run {review.runId}
        </p>
        <p className="digest">
          Source {review.sourceSha256} · Source history {review.lineageSha256}
        </p>
        <p className="digest">
          Link to the source {review.bindingSha256} · Model {review.modelDigest}
        </p>
      </details>
    </article>
  );
}

export function Quality({
  journey,
  shownJourney,
  onBusy,
  onEngineering,
  onKnowledge,
  manualDispatchBlocked = false,
  coordinationOwned = false,
}: {
  /** Not dispatchable now, including while authority is being read again. */
  manualDispatchBlocked?: boolean;
  /** An approved coordination grant starts the reviews, so no manual start is offered. */
  coordinationOwned?: boolean;
  journey: JourneyState;
  /** The last settled journey, for wording only. */
  shownJourney: JourneyState;
  onBusy: (busy: boolean) => void;
  onEngineering: () => void;
  onKnowledge?: (kind: ReviewKind) => void;
}) {
  const latest = useProjectQuery('latest-run', readRun),
    delivery = useProjectQuery('delivery-evidence', readDelivery),
    lead = useProjectQuery('latest-lead', readLead),
    qa = useProjectQuery('latest-qa', readQa),
    proposal = useProjectQuery('repair-proposal', readProposal),
    cycles = useProjectQuery('repair-cycles', readCycles);
  const [historical, setHistorical] = useState('');
  const [testsOpen, setTestsOpen] = useState(false);
  const [scopeOpen, setScopeOpen] = useState(false),
    [atlasOpen, setAtlasOpen] = useState(false),
    [importsOpen, setImportsOpen] = useState(false);
  // A choice from the list of other options. It counts only for the code it was made for.
  const [open, setOpen] = useState<
    | { source: string; panel: 'decide'; kind: ReviewKind }
    | { source: string; panel: 'repair'; planId: string }
    | { source: string; panel: 'ask' }
    | null
  >(null);
  const [picks, setPicks] = useState<Record<string, Record<string, Pick>>>({});
  const reload = () => {
    latest.reload();
    delivery.reload();
    lead.reload();
    qa.reload();
    proposal.reload();
    cycles.reload();
  };
  const action = useOwnerAction(onBusy, reload);
  const readback = (s: AbortSignal) =>
    Promise.all([
      readRun(action.client, action.projectId, s),
      readDelivery(action.client, action.projectId, s),
      readLead(action.client, action.projectId, s),
      readQa(action.client, action.projectId, s),
      readProposal(action.client, action.projectId, s),
      readCycles(action.client, action.projectId, s),
    ]);
  const run = latest.value,
    d = delivery.value?.summary ?? null;
  const error =
    latest.error || delivery.error || lead.error || qa.error || proposal.error || cycles.error;
  const disabled =
    latest.loading ||
    delivery.loading ||
    lead.loading ||
    qa.loading ||
    proposal.loading ||
    cycles.loading ||
    !!error ||
    action.busy ||
    action.uncertain;
  const eligible =
    !!run &&
    !!d &&
    sameSource(run, d) &&
    d.currentSource &&
    d.implementationComplete &&
    !!d.sourceSha256 &&
    !!d.lineageSha256 &&
    run.run.state === 'Generated';
  const reviewActive = lead.value?.state === 'Running' || qa.value?.state === 'Running';
  const reviews = { lead: lead.value, qa: qa.value };
  const step = qualityStep(shownJourney, reviews);
  const generated = run?.run.state === 'Generated' && !!d?.currentSource;
  const plans = useProjectQuery('repair-plans', readPlans, generated);
  const planning = useProjectQuery('implementation-plan', readPlan);
  const policy = useProjectQuery('delegation-policy', readPolicy);
  const root = recoveryRoot(cycles.value ?? [], run?.run.id ?? null);
  const readRoot = useCallback(
    (c: ProductClient, p: string, s: AbortSignal) => readRecovery(c, p, s, root!),
    [root],
  );
  const recovery = useProjectQuery('repair-root:' + String(root), readRoot, !!root);
  const reviewed = (kind: ReviewKind) =>
    reviews[kind]?.state === 'Reviewed' && currentReview(reviews[kind], run, d);
  const usable = (plans.value ?? []).filter((p) => repairable(p, run, d));
  const found = (kind: ReviewKind) =>
    reviewed(kind)
      ? findingRows(reviews[kind], usable.find((p) => p.reviewId === reviews[kind]?.id) ?? null)
      : [];
  const hasFindings = found('lead').length + found('qa').length > 0;
  const runId = run?.run.id ?? '';
  const readTask = useCallback(
    (c: ProductClient, p: string, s: AbortSignal) => readQuestionTask(c, p, s, run!),
    // eslint-disable-next-line react-hooks/exhaustive-deps -- a finished run does not change; the object is new on every read
    [runId],
  );
  const task = useProjectQuery(
    'question-task:' + runId,
    readTask,
    generated && hasFindings && !coordinationOwned,
  );
  const readLastAdvice = useCallback(
    (c: ProductClient, p: string, s: AbortSignal) => readAdvice(c, p, s, runId),
    [runId],
  );
  const advice = useProjectQuery(
    'lead-advice:' + runId,
    readLastAdvice,
    generated && hasFindings && !coordinationOwned,
  );
  const approvedPlan = planning.value?.plan ?? null;
  const answered = action.error ? refusal(action.error) : '';

  function startReview(kind: ReviewKind) {
    if (startDisabled || !run || !d?.sourceSha256) return;
    const source = d.sourceSha256;
    setOpen(null);
    void action.run(
      async (s) =>
        reviewView(
          await action.client.engineering(
            kind === 'lead' ? 'V9StartLeadReview' : 'V9StartQaReview',
            action.projectId,
            s,
            { body: { runId: run.run.id, sourceSha256: source } },
          ),
          action.projectId,
          kind,
        ),
      readback,
    );
  }
  function stopReview(kind: ReviewKind) {
    const r = reviews[kind];
    if (disabled || r?.state !== 'Running') return;
    void action.run(
      async (s) =>
        reviewView(
          await action.client.engineering(
            kind === 'lead' ? 'V9CancelLeadReview' : 'V9CancelQaReview',
            action.projectId,
            s,
            { path: { reviewId: r.id } },
          ),
          action.projectId,
          kind,
          r.id,
        ),
      readback,
    );
  }
  async function saveAnswers(kind: ReviewKind) {
    const review = reviews[kind];
    if (disabled || !review || !reviewed(kind)) return;
    let saved: Awaited<ReturnType<typeof saveDecisions>> | null = null;
    const ok = await action.run(async (s) => {
      saved = await saveDecisions(
        action.client,
        action.projectId,
        s,
        review,
        kind,
        picks[review.id] ?? {},
      );
    }, readback);
    const result = saved as Awaited<ReturnType<typeof saveDecisions>> | null;
    if (ok && result)
      setOpen(
        result.candidatePaths.length
          ? { source: result.sourceSha256, panel: 'repair', planId: result.id }
          : null,
      );
  }
  const startDisabled = disabled || manualDispatchBlocked || !eligible || reviewActive;
  const refresh = (
    <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
      Refresh saved evidence
    </button>
  );
  // The saved state decides the step. The owner can pick another option while nothing is running.
  const choosable =
    !coordinationOwned &&
    ['lead', 'qa', 'decide', 'repair', 'recovery', 'source'].includes(step.target ?? '');
  const chosen = choosable && open && open.source === d?.sourceSha256 ? open : null;
  const panel = chosen?.panel ?? step.target;
  const decideKind = chosen?.panel === 'decide' ? chosen.kind : firstUndecided(reviews, usable);
  const files = usable.filter((p) => p.candidatePaths.length);
  const repairPlan =
    (chosen?.panel === 'repair' ? files.find((p) => p.id === chosen.planId) : null) ??
    files.find((p) => p.id === proposal.value?.id) ??
    files[0] ??
    null;
  const alternate = alternateRoot(
    repairPlan,
    cycles.value ?? [],
    recovery.loading || recovery.error ? null : recovery.value,
    lead.value,
    run,
    d,
  );
  const cy = checkable(cycles.value ?? [], run, d);
  const lineage = !!delivery.value?.details.repair;
  const unsure = usable.find((p) =>
    p.decisions.some((x) => x.classification === 'NeedsVerification'),
  );
  const lookAgain: ReviewKind | null =
    step.target === 'recovery' && shownJourney.status === 'blocked' && !lineage
      ? unsure
        ? planKind(unsure)
        : 'lead'
      : null;
  const repairDisabled =
    disabled || manualDispatchBlocked || plans.loading || !!plans.error || recovery.loading;

  const source = d?.sourceSha256 ?? '';
  const reviewOption = (kind: ReviewKind): Option => ({
    label:
      (reviewed(kind) ? 'Run' : 'Start') +
      ` the ${reviewName(kind)} review` +
      (reviewed(kind) ? ' again' : ''),
    note: reviewed(kind)
      ? 'It makes a new list of findings, and you decide on that list from the start.'
      : 'A local model reads the code. It changes nothing.',
    disabled: startDisabled,
    run: () => startReview(kind),
  });
  const decideOptions = (['lead', 'qa'] as const).flatMap((kind): Option[] => {
    const left = found(kind).filter((f) => !f.decision).length;
    return left && !(panel === 'decide' && decideKind === kind)
      ? [
          {
            label: `Decide on the ${reviewName(kind)} findings`,
            note:
              left +
              (left === 1 ? ' finding has' : ' findings have') +
              ' no decision yet.' +
              (panel === 'repair'
                ? ' After a repair, both reviews start again on the new code.'
                : ''),
            run: () => setOpen({ source, panel: 'decide', kind }),
          },
        ]
      : [];
  });
  const repairOptions = files
    .filter((p) => !(panel === 'repair' && p.id === repairPlan?.id))
    .map((p): Option => ({
      label: `Repair the ${reviewName(planKind(p))} findings`,
      note: 'You already decided on these. The repair still needs your approval.',
      run: () => setOpen({ source, panel: 'repair', planId: p.id }),
    }));
  const askOptions: Option[] =
    panel !== 'ask' && task.value && boundRun(run, approvedPlan) && !advice.value?.running
      ? [
          {
            label: advice.value ? 'Ask the Technical Lead again' : 'Ask the Technical Lead first',
            note: 'It reads the reviews and gives advice. This is optional.',
            run: () => setOpen({ source, panel: 'ask' }),
          },
        ]
      : [];
  const reports: Option = {
    label: 'Read the full review reports',
    note: 'Opens the details below.',
    run: () => reveal('journey-reviews'),
  };
  // After saving, the page may already show the step that the saved state asks for.
  const elsewhere =
    !!chosen &&
    (panel !== step.target ||
      (panel === 'decide' && decideKind !== firstUndecided(reviews, usable)) ||
      (panel === 'repair' && !!repairPlan && repairPlan.id !== proposal.value?.id));
  const back: Option[] = elsewhere
    ? [{ label: 'Go back', note: 'To: ' + step.title, run: () => setOpen(null) }]
    : [];
  const reviewOptions = (['lead', 'qa'] as const)
    .filter((kind) => kind !== panel && kind !== lookAgain)
    .map(reviewOption);
  const running = (['lead', 'qa'] as const).filter((kind) => reviews[kind]?.state === 'Running');
  const { selection, select } = useFloor();
  // A projection of the reviews and cycles this page already read.
  const qualityCanvas = qualityFlow(reviews, cycles.value ?? [], !error);
  const repairDetails: Option = {
    label: 'Show the repair details',
    note: 'Every repair, check and recovery choice.',
    run: () => reveal('journey-repair'),
  };
  let options: Option[] = [];
  if (coordinationOwned) options = [];
  else if (panel === 'lead' || panel === 'qa')
    options = [
      ...decideOptions,
      ...repairOptions,
      ...reviewOptions,
      ...(shownJourney.round
        ? [
            {
              ...repairDetails,
              label: 'See what the check found',
              note: 'Opens the result of the last round below.',
            },
          ]
        : []),
    ];
  else if (panel === 'decide' || panel === 'repair')
    options = [
      ...back,
      ...repairOptions,
      ...decideOptions,
      ...askOptions,
      ...reviewOptions,
      reports,
    ];
  else if (panel === 'ask') options = back;
  else if (panel === 'check')
    options = [
      {
        label: 'Look at the repaired code',
        note: 'Opens the saved files below.',
        run: () => reveal('quality-source'),
      },
      repairDetails,
    ];
  else if (panel === 'recovery')
    options = [
      ...repairOptions,
      ...decideOptions,
      ...askOptions,
      ...(eligible ? reviewOptions : []),
      ...(lookAgain ? [repairDetails] : []),
    ];
  else if (panel === 'source')
    options = [...decideOptions, ...repairOptions, ...reviewOptions, reports];
  else if (running.length)
    options = running.map((kind) => ({
      label: `Stop the ${reviewName(kind)} review`,
      note: 'You can start it again later.',
      disabled,
      run: () => stopReview(kind),
    }));
  else if (shownJourney.stage === 'recovery' && step.target === null) options = [repairDetails];

  const heading =
    panel === step.target
      ? { title: step.title, body: step.body }
      : panel === 'decide'
        ? {
            title: 'Which findings should be fixed?',
            body: 'The local models can be wrong, so decide on each finding. Nothing is saved until you press Save decisions.',
          }
        : panel === 'repair'
          ? {
              title: 'Approve this repair?',
              body: 'Your decisions are saved. Nothing changes in the code until you approve.',
            }
          : {
              title: 'Ask the Technical Lead?',
              body: 'It reads both reviews and tells you what it would do next. This is optional.',
            };
  const decideReview = reviews[decideKind];
  const adviceNote = !coordinationOwned &&
    advice.value &&
    (advice.value.running || ['decide', 'repair', 'recovery'].includes(panel ?? '')) && (
      <AdviceNote
        advice={advice.value}
        policy={policy.value}
        disabled={disabled || policy.loading}
        onWithdraw={() => {
          const shown = policy.value;
          if (shown)
            void action.run(
              (s) => withdrawPermission(action.client, action.projectId, s, shown),
              readback,
            );
        }}
      />
    );
  return (
    <section className="quality">
      <div className="section-heading">
        <h2>Quality & Delivery</h2>
        {step.target !== 'refresh' && refresh}
      </div>
      <FlowSteps stage={flowStage(shownJourney)} repaired={!!cycles.value?.length} />
      <FlowCanvas
        flow={qualityCanvas}
        label="Review and repair flow"
        selectedId={selection?.kind === 'flow' ? selection.node.id : null}
        onSelect={(node) => select({ kind: 'flow', node, page: 'Quality & Delivery' })}
        footer="Findings are counted as the review recorded them. Nothing here is scored."
      />
      <FlowSummary flow={qualityCanvas} label="Review and repair flow" />
      {error && (
        <p role="alert" className="error">
          {error} New review actions disabled.
        </p>
      )}
      {answered && (
        <p role="alert" className="error">
          {answered}
        </p>
      )}
      <section className="quality-next" id="journey-quality" tabIndex={-1} aria-label="Next step">
        <div>
          <p className="eyebrow">{elsewhere ? 'Your choice' : 'Next step'}</p>
          <h3>{heading.title}</h3>
          <p>{heading.body}</p>
          {coordinationOwned && (
            <p className="muted">An approved coordination controls the reviews and repairs.</p>
          )}
          {panel !== 'repair' && adviceNote}
          {!coordinationOwned && (panel === 'lead' || panel === 'qa' || lookAgain) && (
            <button
              className="primary"
              disabled={startDisabled}
              onClick={() => startReview(lookAgain ?? (panel as ReviewKind))}
            >
              {lookAgain
                ? `Run the ${reviewName(lookAgain)} review again`
                : `Start the ${reviewName(panel as ReviewKind)} review`}
            </button>
          )}
          {!coordinationOwned && panel === 'decide' && decideReview && reviewed(decideKind) && (
            <DecidePanel
              review={decideReview}
              kind={decideKind}
              plan={usable.find((p) => p.reviewId === decideReview.id) ?? null}
              picks={picks[decideReview.id] ?? {}}
              onPick={(key, pick) =>
                setPicks((old) => ({
                  ...old,
                  [decideReview.id]: { ...old[decideReview.id], [key]: pick },
                }))
              }
              disabled={repairDisabled}
              onSave={() => void saveAnswers(decideKind)}
            />
          )}
          {!coordinationOwned &&
            panel === 'repair' &&
            (repairPlan ? (
              <RepairPanel
                key={repairPlan.id + ':' + repairPlan.revision}
                plan={repairPlan}
                alternate={!!alternate}
                disabled={repairDisabled}
                onApprove={(paths) => {
                  if (repairDisabled) return;
                  setOpen(null);
                  void action.run(
                    (s) =>
                      approveRepair(
                        action.client,
                        action.projectId,
                        s,
                        repairPlan,
                        paths,
                        alternate,
                      ),
                    readback,
                  );
                }}
              />
            ) : (
              <p role="status">Reading your saved decisions.</p>
            ))}
          {panel === 'repair' && adviceNote}
          {!coordinationOwned && panel === 'check' && (
            <button
              className="primary"
              disabled={disabled || manualDispatchBlocked || !cy}
              onClick={() => {
                if (cy)
                  void action.run(
                    (s) => approveCheck(action.client, action.projectId, s, cy.id),
                    readback,
                  );
              }}
            >
              Approve the check
            </button>
          )}
          {panel === 'ask' && (
            <AskPanel
              plan={approvedPlan}
              sourceSha256={source}
              allowed={questionAllowed(policy.value, approvedPlan)}
              replaces={
                policy.value?.status === 'Approved' && !questionAllowed(policy.value, approvedPlan)
              }
              disabled={
                disabled ||
                manualDispatchBlocked ||
                policy.loading ||
                planning.loading ||
                !!policy.error ||
                !!planning.error
              }
              onAsk={() => {
                if (!run || !d || !approvedPlan) return;
                setOpen(null);
                void action.run(
                  (s) => askTechnicalLead(action.client, action.projectId, s, approvedPlan, run, d),
                  readback,
                );
              }}
            />
          )}
          {panel === 'refresh' && refresh}
          {panel === 'recovery' && !lookAgain && (
            <button className="primary" onClick={() => reveal('journey-repair')}>
              Show the repair details
            </button>
          )}
          {panel === 'source' && (
            <button className="primary" onClick={() => reveal('quality-source')}>
              Go to the source
            </button>
          )}
          {panel === 'evidence' && (
            <button className="primary" onClick={() => reveal('quality-evidence')}>
              Show the evidence
            </button>
          )}
          {panel === 'engineering' && (
            <button className="primary" onClick={onEngineering}>
              Open engineering workspace
            </button>
          )}
        </div>
        <Options options={options} />
      </section>
      {run?.run.state === 'Generated' && (
        <details
          className="quality-fold quality-details"
          id="quality-web-tests"
          onToggle={(e) => setTestsOpen(e.currentTarget.open)}
        >
          <summary>
            Try the page in Docker <small>Test steps that you approve, in a closed container</small>
          </summary>
          {testsOpen && <WebTests key={run.run.id} onBusy={onBusy} />}
        </details>
      )}
      <details className="quality-fold quality-details" id="quality-details" tabIndex={-1}>
        <summary>
          Details <small>Full reports, repair controls, evidence, saved source and tools</small>
        </summary>
        <section id="journey-reviews" tabIndex={-1}>
          <h3>Independent reviews</h3>
          <div className="quality-reviews">
            {(['lead', 'qa'] as const).map((kind) => {
              const r = reviews[kind];
              return (
                <div key={kind}>
                  <p className="eyebrow">Review {kind === 'lead' ? 1 : 2} of 2</p>
                  {r ? (
                    <ReviewDetails review={r} kind={kind} current={currentReview(r, run, d)} />
                  ) : (
                    <article className="planning-card quality-review">
                      <h4>
                        {kind === 'lead' ? 'Lead Software Engineer' : 'QA Engineer'} · Not started
                      </h4>
                      <p className="muted">No saved {reviewName(kind)} review.</p>
                    </article>
                  )}
                </div>
              );
            })}
          </div>
          {onKnowledge && !coordinationOwned && (
            <details>
              <summary>Optional Knowledge for independent review</summary>
              <div className="button-row">
                {(['lead', 'qa'] as const).map((kind) => (
                  <button
                    key={kind}
                    disabled={action.busy || manualDispatchBlocked}
                    onClick={() => onKnowledge(kind)}
                  >
                    Select Knowledge for {reviewName(kind)} review
                  </button>
                ))}
              </div>
            </details>
          )}
        </section>
        <details className="quality-fold">
          <summary>
            Full repair controls <small>Every repair, check and recovery choice</small>
          </summary>
          <RepairWorkspace
            journey={journey}
            onBusy={onBusy}
            run={run}
            delivery={d}
            lead={lead.value}
            qa={qa.value}
            onHistorical={setHistorical}
          />
        </details>
        {delivery.value && (
          <DeliveryPanel
            evidence={delivery.value}
            open={step.target === 'evidence'}
            onHistorical={setHistorical}
          />
        )}
        <section>
          <h3>Source and tools</h3>
          {run && (
            <>
              <details className="quality-fold" id="quality-source" tabIndex={-1}>
                <summary>Inspect saved source and ZIP export</summary>
                <SourceFiles key={run.run.id} run={run} onBusy={onBusy} />
              </details>
              <details
                className="quality-fold"
                onToggle={(e) => setScopeOpen(e.currentTarget.open)}
              >
                <summary>Read source readiness and verification scope</summary>
                {scopeOpen && <ScopeEvidence key={run.run.id} runId={run.run.id} />}
              </details>
              <details
                className="quality-fold"
                onToggle={(e) => setAtlasOpen(e.currentTarget.open)}
              >
                <summary>Explore Code Atlas and retained graph checkpoints</summary>
                {atlasOpen && <AtlasWorkspace key={run.run.id} run={run} />}
              </details>
            </>
          )}
          <details className="quality-fold" onToggle={(e) => setImportsOpen(e.currentTarget.open)}>
            <summary>Import or compare a public GitHub commit</summary>
            {importsOpen && <PublicAtlasImports onBusy={onBusy} />}
          </details>
          {run && (
            <p className="muted">
              Latest run: {run.run.state} · <code className="digest">{run.run.id}</code>
            </p>
          )}
        </section>
        {historical && (
          <>
            <HistoricalSource
              key={historical}
              runId={historical}
              onBusy={onBusy}
              onClose={() => setHistorical('')}
            />
            <HistoricalIssues
              key={'issues:' + historical}
              runId={historical}
              current={run}
              delivery={d}
              onBusy={onBusy}
            />
          </>
        )}
      </details>
    </section>
  );
}
function HistoricalSource({
  runId,
  onBusy,
  onClose,
}: {
  runId: string;
  onBusy: (busy: boolean) => void;
  onClose: () => void;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      runView(await c.engineering('V9EngineeringRun', p, s, { path: { runId } }), p, runId),
    [runId],
  );
  const q = useProjectQuery('run:' + runId, read);
  return (
    <section className="planning-card">
      <div className="section-heading">
        <h3>Exact historical run</h3>
        <button onClick={onClose}>Close historical source</button>
      </div>
      <p className="digest">{runId}</p>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && <SourceFiles run={q.value} onBusy={onBusy} />}
    </section>
  );
}
function DeliveryPanel({
  evidence,
  open,
  onHistorical,
}: {
  evidence: Awaited<ReturnType<typeof readDelivery>>;
  open: boolean;
  onHistorical: (id: string) => void;
}) {
  const d = evidence.summary,
    e = evidence.details;
  return (
    <section id="journey-delivery" tabIndex={-1}>
      <h3>Delivery evidence</h3>
      <p className="muted">Nothing here is a build or a test run. The code has only been read.</p>
      <details className="quality-fold" id="quality-evidence" tabIndex={-1} open={open}>
        <summary>
          What has and has not been checked <small>{d.blockers.length} still required</small>
        </summary>
        <DeliveryReadinessSummary evidence={d} />
        <details>
          <summary>Fingerprints and source history</summary>
          <p className="digest">{d.sourceSha256 ?? 'No source fingerprint'}</p>
          <p className="digest">{d.lineageSha256 ?? 'No source history recorded'}</p>
          {d.artifacts.map((a) => (
            <p key={a.path} className="digest">
              {a.path} · {a.sha256}
            </p>
          ))}
        </details>
        {e.reviews.map((r) => (
          <p key={r.reviewId}>
            {r.role} · {r.state} · {r.current ? 'Current' : 'Not current'} · {r.blockingFindings}{' '}
            blocking findings · {r.acceptedReports} accepted reports
          </p>
        ))}
        {e.smoke.map((s) => (
          <p key={s.id}>
            Smoke receipt {s.id} · {s.state} · {s.status ?? 'No status'} ·{' '}
            {s.current ? 'Current' : 'Historical'} · Cleanup{' '}
            {s.cleanupConfirmed ? 'confirmed' : 'unconfirmed'}
          </p>
        ))}
        {e.repair && (
          <article className="planning-card">
            <h4>Repair history · {e.repair.state}</h4>
            <p>
              {e.repair.consumedAdmissions} consumed / {e.repair.remainingAdmissions} remaining ·{' '}
              {e.repair.openConcerns} open concerns · {e.repair.reason ?? ''}
            </p>
            {e.repair.repairs.map((r) => (
              <div key={r.jobId}>
                <p>
                  {r.strategy} · {r.jobState} · Recheck: {r.recheckState ?? 'None'}
                </p>
                <button onClick={() => onHistorical(r.parentRunId)}>Parent source</button>
                <button onClick={() => onHistorical(r.childRunId)}>Child source</button>
                <p className="digest">
                  Link to the source {r.bindingSha256} · Recheck verdicts{' '}
                  {r.recheckVerdictsSha256 ?? 'Unavailable'}
                </p>
              </div>
            ))}
          </article>
        )}
        {e.behavioral && (
          <details>
            <summary>Behavioral advisory · {e.behavioral.state}</summary>
            <p>
              {e.behavioral.jobState} · {e.behavioral.current ? 'Current' : 'Historical'}
            </p>
            {e.behavioral.receipts.map((r) => (
              <p key={r.criterionId}>
                {r.criterionId} · {r.verdict} · Lease {r.leaseId}
              </p>
            ))}
          </details>
        )}
        {e.coverage && (
          <p>
            Behavioral coverage authority:{' '}
            {e.coverage.current ? 'Matches saved evidence' : 'Not current'} · Driver{' '}
            {e.coverage.driverRevalidated ? 'revalidated' : 'not revalidated'}
          </p>
        )}
        {e.preparation && (
          <article className="planning-card">
            <h4>Acceptance preparation</h4>
            <p>Native cleanup {e.preparation.cleanupPending ? 'pending' : 'not pending'}</p>
            {e.preparation.nativePlan && (
              <p>
                Native review {e.preparation.nativePlan.reviewState} · Proposal{' '}
                {e.preparation.nativePlan.proposalState ?? 'None'}
              </p>
            )}
            <ul>
              {e.preparation.required.map((r, i) => (
                <li key={i}>{r}</li>
              ))}
            </ul>
          </article>
        )}
      </details>
    </section>
  );
}

export function DeliveryReadinessSummary({ evidence: d }: { evidence: Delivery }) {
  return (
    <>
      <section className="quality-readiness" aria-label="Delivery readiness summary">
        <h4>Delivery readiness</h4>
        <p>
          <strong>
            {d.implementationComplete && d.currentSource
              ? 'Current source is available'
              : 'Current source is not established'}
          </strong>{' '}
          · {d.artifacts.length} bound artifact{d.artifacts.length === 1 ? '' : 's'}
        </p>
        <dl className="evidence-grid">
          {Object.entries(d.verification)
            .filter(([k]) => k !== 'mandatoryRuntimeChecks')
            .map(([k, v]) => (
              <div key={k}>
                <dt>{verificationLabels[k] ?? k}</dt>
                <dd>{evidenceLabel(v)}</dd>
              </div>
            ))}
        </dl>
      </section>
      <h4>Current blockers</h4>
      <ul>
        {d.blockers.length ? (
          d.blockers.map((b) => <li key={b}>{evidenceLabel(b)}</li>)
        ) : (
          <li>None recorded</li>
        )}
      </ul>
      <details>
        <summary>Required verification and planned risks</summary>
        <h4>Required verification</h4>
        <ul>
          {[...new Set([...d.requiredVerification, ...d.verification.mandatoryRuntimeChecks])].map(
            (t) => (
              <li key={t}>{t}</li>
            ),
          )}
        </ul>
        <h4>Planned risks</h4>
        <ul>
          {d.plannedRisks.length ? (
            d.plannedRisks.map((r, i) => <li key={i}>{r}</li>)
          ) : (
            <li>None recorded</li>
          )}
        </ul>
      </details>
    </>
  );
}
