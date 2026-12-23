import { useState, useCallback } from 'react';
import type { ProductClient } from './client';
import { useProjectDisplay } from './scope';
import { readRun } from './Engineering';
import { readDelivery, readLead, readQa, ReviewDetails } from './Quality';
import { reviewView, currentReview, type ReviewKind } from './qualityModel';
import { issuePage, type Issue, type Reference } from './issueModel';
import { IssueEvidence } from './IssueWorkspace';
import { readProposal, readCycles, readRecheck, type Cycle } from './repairReadback';
import { taskFileMatches, taskReview, taskIssues, type TaskInspection } from './floorModel';

type FindingReference = { issue: Issue; reference: Reference; runId: string; planSha256: string };
export function ExactReviewEvidence({
  kind,
  reviewId,
  finding,
}: {
  kind: ReviewKind;
  reviewId: string;
  finding?: FindingReference;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      reviewView(
        await c.engineering(kind === 'lead' ? 'V9LeadReview' : 'V9QaReview', p, s, {
          path: { reviewId },
        }),
        p,
        kind,
        reviewId,
      ),
    [kind, reviewId],
  );
  const q = useProjectDisplay('exact-review:' + kind + ':' + reviewId, read);
  const run = useProjectDisplay('latest-run', readRun),
    delivery = useProjectDisplay('delivery-evidence', readDelivery);
  const r = q.value;
  const exact =
    !finding ||
    (r?.runId === finding.runId &&
      r.planSha256 === finding.planSha256 &&
      r.reports.some(
        (f) =>
          f.path === finding.issue.path &&
          f.sourceSha256 === finding.issue.fileSha256 &&
          f.leaseId === finding.reference.leaseId &&
          f.responseSha256 === finding.reference.responseSha256 &&
          finding.reference.findingIndex < f.findings.length,
      ));
  const fresh = !run.loading && !run.error && !delivery.loading && !delivery.error;
  return (
    <section>
      <p className="muted">Saved readback of exact review ID, not an event-time snapshot.</p>
      <p className="digest">{reviewId}</p>
      {q.loading && <p role="status">Reading saved review…</p>}
      {q.error && <p role="alert">{q.error}</p>}
      {!q.loading &&
        !q.error &&
        r &&
        (!exact ? (
          <p role="alert">Review does not match the retained finding reference.</p>
        ) : (
          <ReviewDetails
            review={r}
            kind={kind}
            current={fresh && currentReview(r, run.value, delivery.value?.summary ?? null)}
          />
        ))}
    </section>
  );
}

function CycleRecheck({ cycle }: { cycle: Cycle }) {
  const read = useCallback(
    (c: ProductClient, p: string, s: AbortSignal) => readRecheck(c, p, s, cycle.id),
    [cycle.id],
  );
  const q = useProjectDisplay('repair-recheck:' + cycle.id, read);
  const [selected, setSelected] = useState<Awaited<ReturnType<typeof readRecheck>>>(null);
  return (
    <section>
      <p className="muted">
        Latest saved recheck readback for this exact cycle. Select a receipt to retain its identity.
      </p>
      {q.loading && <p role="status">Reading independent recheck…</p>}
      {q.error && <p role="alert">{q.error}</p>}
      {!q.loading &&
        !q.error &&
        (q.value ? (
          <button onClick={() => setSelected(q.value)}>Inspect recheck · {q.value.state}</button>
        ) : (
          <p>No saved independent recheck for this cycle.</p>
        ))}
      {selected && (
        <>
          <p className="digest">Recheck {selected.id}</p>
          <p>{selected.state} · selected saved evidence; not runtime verification</p>
          {selected.findings?.map((f) => (
            <article className="task-card" key={f.reviewId + ':' + f.path + ':' + f.index}>
              <strong>
                {f.path} · {f.origin}
              </strong>
              <p>
                {f.gate} · {f.state} · {f.verdict}
              </p>
              <p className="digest">
                Review {f.reviewId} · Finding {f.index}
              </p>
              {f.receipt && (
                <>
                  <p>
                    {f.receipt.model} · {f.receipt.rationale}
                  </p>
                  <p className="digest">
                    Lease {f.receipt.leaseId} · Response {f.receipt.responseSha256} · Model{' '}
                    {f.receipt.modelDigest}
                  </p>
                </>
              )}
              {f.observation && (
                <p className="digest">
                  Observed lease {f.observation.leaseId} · Response {f.observation.responseSha256} ·
                  Child lineage {f.observation.childLineageSha256}
                </p>
              )}
            </article>
          ))}
        </>
      )}
    </section>
  );
}

function RepairEvidence({ snapshot }: { snapshot: TaskInspection }) {
  const p = useProjectDisplay('repair-proposal', readProposal),
    cycles = useProjectDisplay('repair-cycles', readCycles);
  const [selected, setSelected] = useState<Cycle | null>(null);
  const run = snapshot.run.run,
    proposal = p.value;
  const findings =
    proposal?.runId === run.id && proposal.planSha256 === run.planSha256
      ? proposal.findings.filter((f) => taskFileMatches(snapshot, f.path, f.fileSha256))
      : [];
  const related =
    cycles.value?.filter(
      (c) =>
        (c.runId === run.id || c.parentRunId === run.id) &&
        c.paths.some((path) => snapshot.files.some((f) => f.path === path)),
    ) ?? [];
  return (
    <section>
      <h4>Repair proposals and lineage</h4>
      {(p.loading || cycles.loading) && <p role="status">Reading saved repair evidence…</p>}
      {(p.error || cycles.error) && <p role="alert">Some repair evidence is unavailable.</p>}
      {!p.loading && !p.error && proposal && findings.length > 0 && (
        <article className="task-card">
          <strong>Saved repair proposal · {proposal.state}</strong>
          <p className="digest">
            Proposal {proposal.id} · Review {proposal.reviewId} · Source {proposal.sourceSha256} ·
            Triage {proposal.triageSha256}
          </p>
          {findings.map((f) => {
            const d = proposal.decisions.find((d) => d.path === f.path && d.index === f.index);
            return (
              <details key={f.path + ':' + f.index}>
                <summary>
                  {f.severity} · {f.path} · {d?.classification ?? 'Not classified'}
                </summary>
                <p>{f.requirement}</p>
                <p>{f.recommendation}</p>
                <p className="digest">
                  Issue {f.issueId} · Finding {f.index} · File {f.fileSha256}
                </p>
                {d && (
                  <p>
                    Classification: {d.classification} · {d.rationale}
                  </p>
                )}
              </details>
            );
          })}
          <p className="muted">Proposal and classification do not authorize a repair.</p>
        </article>
      )}
      {!p.loading && !p.error && !findings.length && (
        <p className="muted">No matching finding in the latest retained proposal readback.</p>
      )}
      <p className="muted">
        Related cycles are bound to the recorded run identity and paths, not assumed to match every
        file hash in this selected snapshot.
      </p>
      {!cycles.loading &&
        !cycles.error &&
        related.map((c) => (
          <article className="task-card" key={c.id}>
            <strong>Repair cycle · {c.jobState}</strong>
            <p>
              {c.runStatus} · {c.phase} · {c.current ? 'Host reports current' : 'Historical'}
            </p>
            <p>{c.paths.join(', ')}</p>
            <p className="digest">
              Cycle {c.id} · Parent {c.parentRunId} · Child {c.runId} · Binding {c.bindingSha256}
            </p>
            <p className="digest">
              Parent source {c.parentSourceSha256} · Child source {c.sourceSha256}
            </p>
            {c.grantId && <p className="digest">Grant {c.grantId}</p>}
            {c.jobState === 'Succeeded' && c.runStatus === 'Generated' && (
              <button onClick={() => setSelected(c)}>Read independent recheck</button>
            )}
          </article>
        ))}
      {selected && <CycleRecheck key={selected.id} cycle={selected} />}
    </section>
  );
}

export function TaskQualityInspector({ snapshot }: { snapshot: TaskInspection }) {
  const runId = snapshot.run.run.id;
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      issuePage(await c.engineering('V9EngineeringIssues', p, s, { query: { runId } }), p, runId),
    [runId],
  );
  const issues = useProjectDisplay('engineering-issues:' + runId, read);
  const lead = useProjectDisplay('latest-lead', readLead),
    qa = useProjectDisplay('latest-qa', readQa),
    delivery = useProjectDisplay('delivery-evidence', readDelivery);
  const [selected, setSelected] = useState<{ kind: ReviewKind; finding: FindingReference } | null>(
    null,
  );
  const matches = taskIssues(snapshot, issues.value);
  const d = !delivery.loading && !delivery.error ? (delivery.value?.summary ?? null) : null;
  return (
    <section>
      <p className="muted">
        Related saved evidence is read separately from the fixed task snapshot. Reviews and issues
        are matched by exact run, plan and file hash.
      </p>
      {(
        [
          ['lead', lead],
          ['qa', qa],
        ] as const
      ).map(([kind, q]) => {
        const current = !q.loading && !q.error && currentReview(q.value, snapshot.run, d),
          review = taskReview(snapshot, q.value, current);
        return (
          <section key={kind}>
            <h4>{kind === 'lead' ? 'Lead' : 'QA'} review</h4>
            {q.loading && <p role="status">Reading review…</p>}
            {q.error && <p role="alert">{q.error}</p>}
            {!q.loading &&
              !q.error &&
              (review ? (
                <ReviewDetails review={review} kind={kind} current={current} />
              ) : (
                <p className="muted">No exact matching report in the latest saved review.</p>
              ))}
          </section>
        );
      })}
      <h4>Saved findings and owner dispositions</h4>
      {issues.loading && <p role="status">Reading saved findings…</p>}
      {issues.error && <p role="alert">{issues.error}</p>}
      {!issues.loading &&
        !issues.error &&
        matches.map((i) => (
          <details key={i.id}>
            <summary>
              {i.state} · {i.severity} · {i.path} · {i.origin}
            </summary>
            <IssueEvidence issue={i} />
            {i.references.map(
              (r) =>
                (i.origin === 'LeadSoftwareEngineer' || i.origin === 'QaEngineer') && (
                  <button
                    key={r.reviewId + ':' + r.findingIndex}
                    onClick={() =>
                      setSelected({
                        kind: i.origin === 'LeadSoftwareEngineer' ? 'lead' : 'qa',
                        finding: {
                          issue: i,
                          reference: r,
                          runId,
                          planSha256: snapshot.run.run.planSha256,
                        },
                      })
                    }
                  >
                    Inspect exact review · finding {r.findingIndex}
                  </button>
                ),
            )}
          </details>
        ))}
      {!issues.loading && !issues.error && !matches.length && (
        <p className="muted">No matching issue in saved readback; not proof of verification.</p>
      )}
      {selected && (
        <ExactReviewEvidence
          key={selected.finding.reference.reviewId + ':' + selected.finding.reference.findingIndex}
          kind={selected.kind}
          reviewId={selected.finding.reference.reviewId}
          finding={selected.finding}
        />
      )}
      <RepairEvidence snapshot={snapshot} />
    </section>
  );
}
