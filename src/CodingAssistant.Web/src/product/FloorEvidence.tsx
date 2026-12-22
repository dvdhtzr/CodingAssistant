import { useState, useCallback } from 'react';
import type { ProductClient } from './client';
import { heldReadback, useProjectDisplay, useProjectScope } from './scope';
import { readPlan } from './Engineering';
import { readInterview } from './Conversation';
import { readDecisions } from './Planning';
import { readDelivery, readLead, readQa, DeliveryReadinessSummary } from './Quality';
import { runView } from './engineeringModel';
import { captureTask, planForRun, type TaskInspection, type FloorRole } from './floorModel';
import { useCoordination } from './CoordinationPanel';
import { labels, roles } from './coordinationGrantModel';
import { type Activity, validId } from './model';
import { InvocationHistoryDetail } from './ObservationHistory';
import { ExactReviewEvidence } from './FloorQualityEvidence';

export function ExactRunInspection({
  runId,
  planSha256,
  workItemId,
  onTask,
}: {
  runId: string;
  planSha256?: string;
  workItemId?: string;
  onTask: (snapshot: TaskInspection) => void;
}) {
  const [open, setOpen] = useState(false);
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      runView(await c.engineering('V9EngineeringRun', p, s, { path: { runId } }), p, runId),
    [runId],
  );
  const q = useProjectDisplay('run:' + runId, read, open);
  const plan = useProjectDisplay('implementation-plan', readPlan, open);
  const run = q.value;
  const bound = !!run && (!planSha256 || run.run.planSha256 === planSha256);
  const tasks = run && bound ? run.tasks.filter((t) => !workItemId || t.id === workItemId) : [];
  return (
    <details open={open} onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary>Read exact saved run</summary>
      <p className="muted">
        Stored run readback by identity, not a reconstruction of source at the event or message
        time. No current run is substituted.
      </p>
      {q.loading && <p role="status">Reading saved run…</p>}
      {q.error && <p role="alert">{q.error}</p>}
      {open && !q.loading && !q.error && run && (
        <>
          {!bound ? (
            <p role="alert">Saved run plan differs from the recorded message. No task adopted.</p>
          ) : (
            <>
              <p>
                {run.run.state} · {run.run.updatedUtc}
              </p>
              <p className="digest">
                Run {run.run.id} · Plan {run.run.planSha256}
              </p>
              {tasks.map((t) => (
                <button
                  className="ef-task"
                  key={t.id}
                  onClick={() => {
                    const snapshot = captureTask(
                      run,
                      t.id,
                      planForRun(run, !plan.loading && !plan.error ? plan.value : null),
                      null,
                      null,
                    );
                    if (snapshot) onTask(snapshot);
                  }}
                >
                  Inspect stored task: {t.title}
                </button>
              ))}
              {!tasks.length && <p>No matching work item in this exact run.</p>}
            </>
          )}
        </>
      )}
    </details>
  );
}

export function EventEvidence({
  event,
  observatoryEnabled,
  onTask,
}: {
  event: Activity;
  observatoryEnabled: boolean;
  onTask: (snapshot: TaskInspection) => void;
}) {
  const { projectId } = useProjectScope();
  const [open, setOpen] = useState(false);
  if (!validId(event.referenceId)) return null;
  const referenceId = event.referenceId;
  if (event.referenceType === 'EngineeringRun')
    return <ExactRunInspection runId={referenceId} onTask={onTask} />;
  if (event.referenceType === 'LeadReview' || event.referenceType === 'QaReview')
    return (
      <details open={open} onToggle={(e) => setOpen(e.currentTarget.open)}>
        <summary>Read exact independent review</summary>
        {open && (
          <ExactReviewEvidence
            kind={event.referenceType === 'LeadReview' ? 'lead' : 'qa'}
            reviewId={referenceId}
          />
        )}
      </details>
    );
  if (
    observatoryEnabled &&
    event.referenceType === 'ObservatoryInvocation' &&
    event.kind === 'ObservatoryInvocationObserved' &&
    event.origin === 'HostObservation'
  )
    return (
      <>
        <details open={open} onToggle={(e) => setOpen(e.currentTarget.open)}>
          <summary>Invocation evidence through event #{event.sequence}</summary>
          {open && (
            <InvocationHistoryDetail invocationId={referenceId} watermark={event.sequence} />
          )}
        </details>
        <a
          href={'/observatory?project=' + projectId + '&view=history&invocation=' + referenceId}
          target="_blank"
          rel="noopener noreferrer"
        >
          Open exact invocation in Observatory ↗
        </a>
      </>
    );
  return null;
}

export function RoleSavedOutput({ role, name }: { role: FloorRole; name: string }) {
  const interview = useProjectDisplay('interview', readInterview, role === 'ProductOwner');
  const decisions = useProjectDisplay('decisions', readDecisions, role === 'SolutionArchitect');
  const plan = useProjectDisplay('implementation-plan', readPlan, role === 'TechnicalLead');
  const lead = useProjectDisplay('latest-lead', readLead, role === 'LeadSoftwareEngineer');
  const qa = useProjectDisplay('latest-qa', readQa, role === 'QaEngineer');
  const coordination = heldReadback(useCoordination());
  const spec = interview.value?.specification,
    latestPlan = plan.value?.plan;
  const query =
    role === 'ProductOwner'
      ? interview
      : role === 'SolutionArchitect'
        ? decisions
        : role === 'TechnicalLead'
          ? plan
          : role === 'LeadSoftwareEngineer'
            ? lead
            : role === 'QaEngineer'
              ? qa
              : null;
  const review =
    role === 'LeadSoftwareEngineer' ? lead.value : role === 'QaEngineer' ? qa.value : null;
  const [reviewId, setReviewId] = useState<string | null>(null);
  const grants = [coordination.value?.planning, coordination.value?.source];
  return (
    <section>
      <h4>Latest saved role outputs</h4>
      <p className="muted">Current role readback; not a historical invocation snapshot.</p>
      {query?.loading && <p role="status">Refreshing saved role output…</p>}
      {query?.error && <p role="alert">Role output unavailable.</p>}
      {!query?.loading && !query?.error && (
        <>
          {role === 'ProductOwner' && (
            <>
              {interview.value?.messages.at(-1) && (
                <details>
                  <summary>Latest saved interview turn · #{interview.value.lastSequence}</summary>
                  <p className="saved-text">{interview.value.messages.at(-1)?.content}</p>
                </details>
              )}
              {spec ? (
                <details>
                  <summary>
                    Specification v{spec.version} · {spec.status}
                  </summary>
                  <p className="digest">{spec.sha256}</p>
                  <p>{spec.model}</p>
                  <pre className="saved-text">{spec.content}</pre>
                </details>
              ) : (
                <p className="muted">No saved specification.</p>
              )}
            </>
          )}
          {role === 'SolutionArchitect' && (
            <>
              {decisions.value?.decisions.map((d) => (
                <details key={d.topic + ':' + d.revision}>
                  <summary>
                    {d.topic} r{d.revision} · {d.effectiveStatus}
                  </summary>
                  <p className="digest">{d.proposalSha256}</p>
                  <p>{d.rationale}</p>
                  {d.options.map((o) => (
                    <p key={o.id}>
                      {o.label}
                      {o.id === d.recommendedOptionId ? ' · Recommended' : ''}
                      {o.id === d.selectedOptionId ? ' · Approved choice' : ''}: {o.benefit} /{' '}
                      {o.tradeoff}
                    </p>
                  ))}
                </details>
              ))}
              {!decisions.value?.decisions.length && (
                <p className="muted">No saved architecture proposals.</p>
              )}
            </>
          )}
          {role === 'TechnicalLead' &&
            (latestPlan ? (
              <details>
                <summary>
                  Implementation plan r{latestPlan.revision} · {latestPlan.effectiveStatus}
                </summary>
                <p className="digest">{latestPlan.planSha256}</p>
                <p>{latestPlan.outline.summary}</p>
                {latestPlan.outline.tasks.map((t) => (
                  <p key={t.id}>
                    {t.title} · Depends on {t.dependsOn.join(', ') || 'none'}
                  </p>
                ))}
              </details>
            ) : (
              <p className="muted">No saved implementation plan.</p>
            ))}
          {review && (
            <button onClick={() => setReviewId(review.id)}>
              Inspect saved review · {review.state}
            </button>
          )}
          {(role === 'LeadSoftwareEngineer' || role === 'QaEngineer') && !review && (
            <p className="muted">No saved independent review.</p>
          )}
        </>
      )}
      {reviewId && (role === 'LeadSoftwareEngineer' || role === 'QaEngineer') && (
        <ExactReviewEvidence
          key={reviewId}
          kind={role === 'LeadSoftwareEngineer' ? 'lead' : 'qa'}
          reviewId={reviewId}
        />
      )}
      <details>
        <summary>Latest saved coordination receipts</summary>
        {coordination.loading && <p role="status">Refreshing authority readback…</p>}
        {coordination.error && <p role="alert">Coordination readback unavailable.</p>}
        {!coordination.loading &&
          !coordination.error &&
          grants.map(
            (g) =>
              g &&
              g.operations
                .filter((o) => roles[o.operation] === name)
                .map((o) => (
                  <article key={o.id} className="task-card">
                    <strong>{labels[o.operation]}</strong>
                    <p>
                      {g.state} · {o.state} · Job {o.jobState ?? 'not recorded'}
                    </p>
                    <p className="digest">
                      Grant {g.grantId} · Intent {o.id} · Job {o.jobId}
                    </p>
                    <p>
                      {o.receiptPresent ? 'Terminal receipt present' : 'No terminal receipt'} ·{' '}
                      {o.durableSuccessPair ? 'Durable success pair' : 'No durable success pair'}
                    </p>
                    {o.resultSha256 && <p className="digest">Result {o.resultSha256}</p>}
                  </article>
                )),
          )}
        <p className="muted">
          Saved role operation metadata, not a verification or new authorization.
        </p>
      </details>
    </section>
  );
}

export function ProjectDeliveryInspection({ selected }: { selected: boolean }) {
  const [open, setOpen] = useState(false);
  const q = useProjectDisplay('delivery-evidence', readDelivery, !selected || open);
  const d = q.value?.summary;
  const content = (
    <>
      <p className="muted">Current project readback, separate from any historical selection.</p>
      {q.loading && <p role="status">Reading delivery readiness…</p>}
      {q.error && <p role="alert">Delivery readback unavailable.</p>}
      {!q.loading && !q.error && d && (
        <>
          <DeliveryReadinessSummary evidence={d} />
          <p className="digest">
            Run {d.runId ?? 'Unavailable'} · Source {d.sourceSha256 ?? 'Unavailable'}
          </p>
          <p className="error">
            Product acceptance and delivery remain unavailable. Source and static review do not
            establish successful functional tests.
          </p>
        </>
      )}
    </>
  );
  return selected ? (
    <details open={open} onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary>Current project delivery readiness</summary>
      {open && content}
    </details>
  ) : (
    <section>
      <h3>Delivery readiness</h3>
      {content}
    </section>
  );
}
