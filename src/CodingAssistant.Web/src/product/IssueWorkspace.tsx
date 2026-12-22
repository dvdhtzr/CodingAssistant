import { useCallback, useState } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import { record } from './planningModel';
import { runView, type Run, type Delivery } from './engineeringModel';
import {
  issuePage,
  canonicalReferences,
  referencesDigest,
  dispositionBody,
  verificationBody,
  verificationView,
  type Issue,
  type IssuePage,
} from './issueModel';
import { safeInteger } from './model';
import type { ProductSchemas as S } from './generated/engineering.generated';

type SavedVerification = { request: S['VerifyIssueRequest']; id: string };
function IssueActions({
  issue,
  page,
  original,
  current,
  delivery,
  blocked,
  onBusy,
  reload,
  readPage,
}: {
  issue: Issue;
  page: IssuePage;
  original: Run;
  current: Run | null;
  delivery: Delivery | null;
  blocked: boolean;
  onBusy: (busy: boolean) => void;
  reload: () => void;
  readPage: (c: ProductClient, p: string, s: AbortSignal) => Promise<IssuePage>;
}) {
  const [rationale, setRationale] = useState('');
  const [prepared, setPrepared] = useState<
    | { kind: 'dispose'; body: S['RecordIssueDispositionRequest']; references: string }
    | { kind: 'verify'; body: S['VerifyIssueRequest'] }
    | null
  >(null);
  const [jobs, setJobs] = useState<SavedVerification[]>([]);
  const [message, setMessage] = useState('');
  const action = useOwnerAction(onBusy, reload);
  const readback = (s: AbortSignal) => readPage(action.client, action.projectId, s);
  const disabled = blocked || action.busy || action.uncertain;
  let canDispose = false;
  try {
    dispositionBody(issue, rationale);
    canDispose = true;
  } catch {
    /* No eligible rationale or issue. */
  }
  const canVerify =
    !!current &&
    !!delivery &&
    original.run.id !== current.run.id &&
    original.run.state === 'Generated' &&
    current.run.state === 'Generated' &&
    delivery.currentSource &&
    !!delivery.lineageSha256 &&
    !!issue.sourceExcerpt &&
    issue.references.length > 0;
  async function prepareVerification() {
    setMessage('');
    try {
      setPrepared({
        kind: 'verify',
        body: await verificationBody(original, page, issue, current, delivery),
      });
    } catch {
      setMessage(
        'The retained original issue and current candidate cannot be bound. No request sent.',
      );
    }
  }
  function prepareDisposition() {
    try {
      setPrepared({
        kind: 'dispose',
        body: dispositionBody(issue, rationale),
        references: canonicalReferences(issue.references),
      });
    } catch {
      setMessage('This issue cannot be dispositioned.');
    }
  }
  function submit() {
    if (disabled || !prepared) return;
    const exact = prepared;
    setPrepared(null);
    setMessage('');
    void action.run(async (s) => {
      const fresh = await readback(s),
        now = fresh.issues.find((i) => i.id === issue.id);
      if (!now) throw Error('Issue no longer available');
      if (exact.kind === 'dispose') {
        const body = dispositionBody(now, exact.body.rationale);
        if (
          JSON.stringify(body) !== JSON.stringify(exact.body) ||
          canonicalReferences(now.references) !== exact.references
        )
          throw Error('Issue changed since confirmation');
        const expected = await referencesDigest(now.references);
        const saved = record(
          await action.client.engineering('V9IssueDisposition', action.projectId, s, {
            path: { issueId: now.id },
            body,
          }),
        );
        if (
          saved.issueId !== now.id ||
          safeInteger(saved.revision, 1) !== Number(body.expectedRevision) + 1 ||
          saved.decision !== 'Dispose' ||
          saved.referencesSha256 !== expected ||
          saved.rationale !== body.rationale
        )
          throw Error('Disposition response differs from reviewed references');
        setMessage('Owner disposition recorded. This does not verify the software.');
      } else {
        const latest = await action.client.engineering('V9DeliveryEvidence', action.projectId, s);
        if (
          latest.runId !== exact.body.candidateRunId ||
          latest.sourceSha256 !== exact.body.candidateSourceSha256 ||
          latest.lineageSha256 !== exact.body.candidateLineageSha256 ||
          !latest.currentSource ||
          latest.verified !== false ||
          latest.executionEnabled !== false
        )
          throw Error('Candidate changed since confirmation');
        const body = await verificationBody(original, fresh, now, current, delivery);
        if (JSON.stringify(body) !== JSON.stringify(exact.body))
          throw Error('Issue changed since confirmation');
        const saved = verificationView(
          await action.client.engineering('V9VerifyIssue', action.projectId, s, { body }),
          body,
        );
        setJobs((old) =>
          old.some((j) => j.id === saved.id) ? old : [...old, { id: saved.id, request: body }],
        );
        setMessage('Independent evidence job recorded. No issue closure or runtime verification.');
      }
    }, readback);
  }
  return (
    <div>
      {issue.origin === 'LeadSoftwareEngineer' &&
        ['Architecture', 'Maintainability'].includes(issue.category) &&
        issue.state === 'Open' && (
          <div>
            <label>
              Owner disposition rationale
              <textarea
                value={rationale}
                maxLength={1600}
                rows={3}
                disabled={disabled || !!prepared}
                onChange={(e) => setRationale(e.target.value)}
              />
            </label>
            <button disabled={disabled || !canDispose || !!prepared} onClick={prepareDisposition}>
              Review owner disposition
            </button>
          </div>
        )}
      {canVerify && (
        <button disabled={disabled || !!prepared} onClick={() => void prepareVerification()}>
          Review independent static recheck against current candidate
        </button>
      )}
      {prepared && (
        <div className="confirmation">
          <p>
            {prepared.kind === 'dispose'
              ? 'Record this rationale for the exact static Lead finding? Disposition is not verification.'
              : 'Authorize an independent static evidence job against the selected historical issue and current saved candidate?'}
          </p>
          {prepared.kind === 'dispose' ? (
            <p>{prepared.body.rationale}</p>
          ) : (
            <>
              <p className="digest">
                Original {prepared.body.originalRunId} · References {prepared.body.referencesSha256}
              </p>
              <p className="digest">
                Candidate {prepared.body.candidateRunId} · Source{' '}
                {prepared.body.candidateSourceSha256} · Lineage{' '}
                {prepared.body.candidateLineageSha256}
              </p>
            </>
          )}
          <button className="primary" disabled={disabled} onClick={submit}>
            Confirm {prepared.kind === 'dispose' ? 'disposition' : 'static recheck'}
          </button>
          <button onClick={() => setPrepared(null)}>Cancel</button>
        </div>
      )}
      {action.error && <p role="alert">{action.error}</p>}
      {message && <p role="status">{message}</p>}
      {action.uncertain && (
        <button onClick={() => void action.reconcile(readback)}>Reconcile issue readback</button>
      )}
      {jobs.map((j) => (
        <VerificationReceipt key={j.id} saved={j} />
      ))}
    </div>
  );
}
function VerificationReceipt({ saved }: { saved: SavedVerification }) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      verificationView(
        await c.engineering('V9IssueVerification', p, s, { path: { id: saved.id } }),
        saved.request,
        saved.id,
      ),
    [saved],
  );
  const q = useProjectQuery('issue-verification:' + saved.id, read);
  return (
    <article className="task-card">
      <h4>Independent static recheck</h4>
      <p className="digest">{saved.id}</p>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <>
          <p>
            {q.value.state} · {q.value.current ? 'Current evidence' : 'Historical or unproven'} ·{' '}
            {q.value.model}
          </p>
          <p>Gate: {q.value.gate}</p>
          {q.value.errorCode && <p>{q.value.errorCode}</p>}
          {q.value.receipt && (
            <>
              <p>
                Verdict: {q.value.receipt.verdict} · Gate: {q.value.receipt.gate}
              </p>
              <p className="digest">
                Lease {q.value.receipt.leaseId ?? 'No model call'} · Response{' '}
                {q.value.receipt.responseSha256 ?? 'None'} · Rationale{' '}
                {q.value.receipt.rationaleSha256 ?? 'None'}
              </p>
            </>
          )}
        </>
      )}
      <button disabled={q.loading} onClick={q.reload}>
        Refresh static recheck
      </button>
      <p className="muted">No issue closure, source write or runtime verification.</p>
    </article>
  );
}
export function Issues({
  run,
  current,
  delivery,
  onBusy,
}: {
  run: Run;
  current: Run | null;
  delivery: Delivery | null;
  onBusy: (busy: boolean) => void;
}) {
  const runId = run.run.id;
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      issuePage(await c.engineering('V9EngineeringIssues', p, s, { query: { runId } }), p, runId),
    [runId],
  );
  const q = useProjectQuery('engineering-issues:' + runId, read);
  return (
    <section>
      <h4>Saved engineering issues</h4>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value?.issues.map((i) => (
        <details key={i.id}>
          <summary>
            {i.state} · {i.severity} · {i.path} · {i.origin}
          </summary>
          <IssueEvidence issue={i} />
          <IssueActions
            key={i.id}
            issue={i}
            page={q.value!}
            original={run}
            current={current}
            delivery={delivery}
            blocked={q.loading || !!q.error}
            onBusy={onBusy}
            reload={q.reload}
            readPage={read}
          />
        </details>
      ))}
      <p className="muted">
        Issue closure is the existing owner disposition ledger, not inferred from repair or recheck
        results.
      </p>
    </section>
  );
}
export function HistoricalIssues({
  runId,
  current,
  delivery,
  onBusy,
}: {
  runId: string;
  current: Run | null;
  delivery: Delivery | null;
  onBusy: (busy: boolean) => void;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      runView(await c.engineering('V9EngineeringRun', p, s, { path: { runId } }), p, runId),
    [runId],
  );
  const q = useProjectQuery('run:' + runId, read);
  return (
    <section>
      <h4>Historical finding evidence</h4>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && !q.error && !q.loading && (
        <Issues run={q.value} current={current} delivery={delivery} onBusy={onBusy} />
      )}
    </section>
  );
}

export function IssueEvidence({ issue: i }: { issue: Issue }) {
  return (
    <>
      <p>{i.requirement}</p>
      <pre className="saved-text">{i.evidence}</pre>
      <p>{i.recommendation}</p>
      <p className="digest">
        Issue {i.id} · File {i.fileSha256}
      </p>
      {i.references.map((r) => (
        <p key={r.reviewId + ':' + r.findingIndex} className="digest">
          Review {r.reviewId} · Finding {r.findingIndex} · Lease {r.leaseId} ·{' '}
          {r.current ? 'Current reference' : 'Historical reference'} · {r.responseSha256}
        </p>
      ))}
      {i.dispositions.map((d) => (
        <p key={d.revision}>
          {d.decision} r{d.revision} · {d.rationale} · {d.referencesSha256}
        </p>
      ))}
    </>
  );
}
