import { SavedFileText } from './SavedFileText';
import type { JourneyState } from './journeyModel';
import { useState, useCallback } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import { readRun } from './Engineering';
import {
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
import { readCycles, readProposal } from './repairReadback';
import { HistoricalIssues } from './IssueWorkspace';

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
  const [scopeOpen, setScopeOpen] = useState(false),
    [atlasOpen, setAtlasOpen] = useState(false),
    [importsOpen, setImportsOpen] = useState(false);
  const [confirm, setConfirm] = useState<{
    kind: ReviewKind;
    verb: 'start' | 'stop';
    binding: string;
  } | null>(null);
  const reload = () => {
    latest.reload();
    delivery.reload();
    lead.reload();
    qa.reload();
  };
  const action = useOwnerAction(onBusy, reload);
  const readback = (s: AbortSignal) =>
    Promise.all([
      readRun(action.client, action.projectId, s),
      readDelivery(action.client, action.projectId, s),
      readLead(action.client, action.projectId, s),
      readQa(action.client, action.projectId, s),
    ]);
  const run = latest.value,
    d = delivery.value?.summary ?? null;
  const error = latest.error || delivery.error || lead.error || qa.error;
  const disabled =
    latest.loading ||
    delivery.loading ||
    lead.loading ||
    qa.loading ||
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
  const key = (kind: ReviewKind, verb: 'start' | 'stop') =>
    verb === 'start'
      ? (d?.runId ?? '') + ':' + (d?.sourceSha256 ?? '') + ':' + (d?.lineageSha256 ?? '')
      : ((kind === 'lead' ? lead.value : qa.value)?.bindingSha256 ?? '');
  function dispatch() {
    if (
      disabled ||
      !confirm ||
      key(confirm.kind, confirm.verb) !== confirm.binding ||
      (manualDispatchBlocked && confirm.verb === 'start')
    )
      return;
    const { kind, verb } = confirm;
    setConfirm(null);
    const r = kind === 'lead' ? lead.value : qa.value;
    if (verb === 'start' && eligible && !reviewActive && run && d?.sourceSha256)
      void action.run(
        async (s) =>
          reviewView(
            await action.client.engineering(
              kind === 'lead' ? 'V9StartLeadReview' : 'V9StartQaReview',
              action.projectId,
              s,
              { body: { runId: run.run.id, sourceSha256: d.sourceSha256 } },
            ),
            action.projectId,
            kind,
          ),
        readback,
      );
    if (verb === 'stop' && r?.state === 'Running')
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
  const reviews = { lead: lead.value, qa: qa.value };
  const step = qualityStep(shownJourney, reviews);
  const repairOpen =
    shownJourney.stage === 'recovery' || !!proposal.value?.current || !!cycles.value?.length;
  const startDisabled = disabled || manualDispatchBlocked || !eligible || reviewActive || !!confirm;
  const refresh = (
    <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
      Refresh saved evidence
    </button>
  );
  const start = (kind: ReviewKind, primary = false) => (
    <button
      className={primary ? 'primary' : undefined}
      disabled={startDisabled}
      onClick={() => setConfirm({ kind, verb: 'start', binding: key(kind, 'start') })}
    >
      Start independent {kind === 'lead' ? 'Lead' : 'QA'} review
    </button>
  );
  const confirmation = confirm && (
    <div className="confirmation">
      <p>
        {confirm.verb === 'start'
          ? 'Have the configured local reviewer read exactly this saved source?'
          : 'Stop this exact independent review?'}
      </p>
      <p className="digest">{confirm.binding}</p>
      <div className="button-row">
        <button
          className="primary"
          disabled={
            disabled ||
            (manualDispatchBlocked && confirm.verb === 'start') ||
            key(confirm.kind, confirm.verb) !== confirm.binding
          }
          onClick={dispatch}
        >
          Confirm {confirm.verb}
        </button>
        <button onClick={() => setConfirm(null)}>Cancel</button>
      </div>
    </div>
  );
  // The confirmation opens beside the button that asked for it.
  const confirmInStep = confirm?.verb === 'start' && confirm.kind === step.target;
  function reveal(id: string) {
    const target = document.getElementById(id);
    if (!target) return;
    for (let e: HTMLElement | null = target; e; e = e.parentElement)
      if (e instanceof HTMLDetailsElement) e.open = true;
    target.focus({ preventScroll: true });
    target.scrollIntoView({ block: 'start' });
  }
  return (
    <section className="quality">
      <div className="section-heading">
        <h2>Quality & Delivery</h2>
        {step.target !== 'refresh' && refresh}
      </div>
      {error && (
        <p role="alert" className="error">
          {error} New review actions disabled.
        </p>
      )}
      {action.error && (
        <p role="alert" className="error">
          {action.error}
        </p>
      )}
      <section className="quality-next" aria-label="Next step">
        <p className="eyebrow">Next step</p>
        <h3>{step.title}</h3>
        <p>{step.body}</p>
        {(step.target === 'lead' || step.target === 'qa') &&
          (coordinationOwned ? (
            <p className="muted">An approved coordination controls the reviews.</p>
          ) : confirmInStep ? (
            confirmation
          ) : (
            start(step.target, true)
          ))}
        {step.target === 'refresh' && refresh}
        {step.target === 'repair' && (
          <button className="primary" onClick={() => reveal('journey-repair')}>
            Go to repair
          </button>
        )}
        {step.target === 'source' && (
          <button className="primary" onClick={() => reveal('quality-source')}>
            Go to the source
          </button>
        )}
        {step.target === 'evidence' && (
          <button className="primary" onClick={() => reveal('quality-evidence')}>
            Show the evidence
          </button>
        )}
        {step.target === 'engineering' && (
          <button className="primary" onClick={onEngineering}>
            Open engineering workspace
          </button>
        )}
      </section>
      <section id="journey-reviews" tabIndex={-1}>
        <h3>Independent reviews</h3>
        <div className="quality-reviews">
          {(['lead', 'qa'] as const).map((kind) => {
            const r = reviews[kind],
              name = kind === 'lead' ? 'Lead' : 'QA';
            return (
              <div key={kind} data-next={step.target === kind}>
                <p className="eyebrow">Review {kind === 'lead' ? 1 : 2} of 2</p>
                {r ? (
                  <ReviewDetails review={r} kind={kind} current={currentReview(r, run, d)} />
                ) : (
                  <article className="planning-card quality-review">
                    <h4>
                      {kind === 'lead' ? 'Lead Software Engineer' : 'QA Engineer'} · Not started
                    </h4>
                    <p className="muted">No saved {name} review.</p>
                  </article>
                )}
                {!coordinationOwned && step.target !== kind && r?.state !== 'Running' && (
                  <details>
                    <summary>
                      {r?.state === 'Reviewed' && currentReview(r, run, d)
                        ? `Request another independent ${name} review`
                        : `Start the ${name} review now instead`}
                    </summary>
                    {!eligible && (
                      <p className="muted">
                        A review can start once the saved source is complete and its history is
                        recorded.
                      </p>
                    )}
                    {start(kind)}
                  </details>
                )}
                {r?.state === 'Running' && (
                  <button
                    disabled={disabled || !!confirm}
                    onClick={() => setConfirm({ kind, verb: 'stop', binding: key(kind, 'stop') })}
                  >
                    Stop {name} review
                  </button>
                )}
                {confirm?.kind === kind && !confirmInStep && confirmation}
              </div>
            );
          })}
        </div>
        {onKnowledge && !coordinationOwned && (
          <details>
            <summary>Optional Knowledge for independent review</summary>
            <div className="button-row">
              <button
                disabled={action.busy || manualDispatchBlocked}
                onClick={() => onKnowledge('lead')}
              >
                Select Knowledge for Lead review
              </button>
              <button
                disabled={action.busy || manualDispatchBlocked}
                onClick={() => onKnowledge('qa')}
              >
                Select Knowledge for QA review
              </button>
            </div>
          </details>
        )}
      </section>
      <details className="quality-fold quality-details" id="quality-details" tabIndex={-1}>
        <summary>
          Details <small>Repair, evidence, saved source and tools</small>
        </summary>
        <details className="quality-fold" open={repairOpen}>
          <summary>
            Repair <small>{repairOpen ? 'In use' : 'Only if the reviews find problems'}</small>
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
