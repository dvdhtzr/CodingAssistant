import type { JourneyState } from './journeyModel';
import { useState, useCallback, useEffect, type FormEvent } from 'react';
import { planningFocus, decisionState } from './collaborationPresentation';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import { SpecificationApproval, useInterview } from './Conversation';
import { EngineeringReviewInbox } from './EngineeringReviewInbox';
import {
  currentDecision,
  decisionReview,
  planApproval,
  requiredTopics,
  record,
  text,
  type Decision,
  type Plan,
  type Specification,
} from './planningModel';
import type { ProductSchemas as S } from './generated/next.generated';

export const readDecisions = (client: ProductClient, id: string, signal: AbortSignal) =>
  client.decisions(id, signal);
export const readPlan = (client: ProductClient, id: string, signal: AbortSignal) =>
  client.plan(id, signal);
const label = (topic: string) =>
  topic === 'technology-stack'
    ? 'Technology stack'
    : topic === 'architecture-style'
      ? 'Architecture style'
      : topic;
type DecisionAction = (
  decision: Decision,
  action: 'Approve' | 'Defer',
  selected: string | null,
) => void;

function DecisionCard({
  decision,
  eligible,
  disabled,
  primary = false,
  review,
}: {
  decision: Decision;
  eligible: boolean;
  disabled: boolean;
  primary?: boolean;
  review: DecisionAction;
}) {
  const [selection, setSelection] = useState(
    decision.selectedOptionId ?? decision.recommendedOptionId,
  );
  const [defer, setDefer] = useState(false);
  const canReview = eligible && decision.status === 'Proposed';
  return (
    <article className="planning-card">
      <h3>
        {label(decision.topic)} · revision {decision.revision}
      </h3>
      <p className="muted">
        {decision.effectiveStatus}
        {!eligible ? ' · Not bound to current approved specification' : ''}
      </p>
      <p className="saved-text">{decision.rationale}</p>
      {decision.options
        .filter((option) => option.id === decision.recommendedOptionId)
        .map((option) => (
          <div key={option.id} className="option-card journey-recommended-option">
            <label>
              <input
                type="radio"
                name={'option-' + decision.topic + '-' + decision.revision}
                checked={selection === option.id}
                disabled={!canReview || disabled || defer}
                onChange={() => setSelection(option.id)}
              />
              {option.label} · Recommended
              {option.id === decision.selectedOptionId ? ' · Approved choice' : ''}
            </label>
            <p>
              <strong>Benefit:</strong> {option.benefit}
            </p>
            <p>
              <strong>Tradeoff:</strong> {option.tradeoff}
            </p>
            {option.runtimeProfileId && (
              <p className="muted">Runtime profile: {option.runtimeProfileId} (planning only)</p>
            )}
          </div>
        ))}
      {decision.options.some((o) => o.id !== decision.recommendedOptionId) && (
        <details>
          <summary>
            Other options (
            {decision.options.filter((o) => o.id !== decision.recommendedOptionId).length})
            {selection !== decision.recommendedOptionId
              ? ' · Selected: ' + (decision.options.find((o) => o.id === selection)?.label ?? '')
              : ''}
          </summary>
          {decision.options
            .filter((option) => option.id !== decision.recommendedOptionId)
            .map((option) => (
              <div key={option.id} className="option-card">
                <label>
                  <input
                    type="radio"
                    name={'option-' + decision.topic + '-' + decision.revision}
                    checked={selection === option.id}
                    disabled={!canReview || disabled || defer}
                    onChange={() => setSelection(option.id)}
                  />
                  {option.label}
                  {option.id === decision.selectedOptionId ? ' · Approved choice' : ''}
                </label>
                <p>
                  <strong>Benefit:</strong> {option.benefit}
                </p>
                <p>
                  <strong>Tradeoff:</strong> {option.tradeoff}
                </p>
                {option.runtimeProfileId && (
                  <p className="muted">
                    Runtime profile: {option.runtimeProfileId} (planning only)
                  </p>
                )}
              </div>
            ))}
        </details>
      )}
      <details>
        <summary>Exact proposal binding</summary>
        <code className="digest">{decision.proposalSha256}</code>
      </details>
      {decision.status === 'Approved' && (
        <p>
          Approved choice:{' '}
          {decision.options.find((o) => o.id === decision.selectedOptionId)?.label ?? 'Unavailable'}
        </p>
      )}
      {canReview && !defer && (
        <div className="confirmation">
          <p>
            Approve{' '}
            {decision.options.find((o) => o.id === selection)?.label ?? 'the selected option'} at
            exact revision {decision.revision}? Planning only; no source generation or execution
            consent.
          </p>
          <div className="button-row">
            <button
              disabled={disabled || !decision.options.some((o) => o.id === selection)}
              className={primary ? 'primary' : undefined}
              onClick={() => review(decision, 'Approve', selection)}
            >
              Approve architecture choice
            </button>
            <button disabled={disabled} onClick={() => setDefer(true)}>
              Defer decision
            </button>
          </div>
        </div>
      )}
      {canReview && defer && (
        <div className="confirmation">
          <p>Defer this exact proposal at revision {decision.revision}?</p>
          <div className="button-row">
            <button
              disabled={disabled}
              onClick={() => {
                setDefer(false);
                review(decision, 'Defer', null);
              }}
            >
              Confirm deferral
            </button>
            <button disabled={disabled} onClick={() => setDefer(false)}>
              Cancel
            </button>
          </div>
        </div>
      )}
    </article>
  );
}

function History({ topic }: { topic: string }) {
  const read = useCallback(
    (client: ProductClient, id: string, signal: AbortSignal) =>
      client.decisionHistory(id, topic, signal),
    [topic],
  );
  const query = useProjectQuery('decision-history:' + topic, read);
  return (
    <div className="decision-history">
      {query.error && <p role="alert">{query.error}</p>}
      {query.loading && <p role="status">Reading decision history…</p>}
      {query.value?.decisions.map((d) => (
        <details key={d.proposalSha256}>
          <summary>
            Revision {d.revision} · {d.effectiveStatus}
          </summary>
          <DecisionCard decision={d} eligible={false} disabled review={() => {}} />
        </details>
      ))}
    </div>
  );
}

const readProfiles = async (c: ProductClient, _p: string, s: AbortSignal) => {
  const v = record(await c.runtimeProfiles(s));
  if (
    v.registryExecutionAvailable !== false ||
    !Array.isArray(v.profiles) ||
    v.profiles.length > 100
  )
    throw Error('Invalid runtime profile registry');
  return v.profiles.map((raw) => {
    const p = record(raw);
    if (p.executableViaRegistry !== false) throw Error('Unexpected executable profile');
    return {
      id: text(p.id, 80),
      description: text(p.description, 2000),
      status: text(p.qualificationStatus, 100),
    };
  });
};
function RuntimeProfileSelect({
  value,
  onChange,
  disabled,
}: {
  value: string;
  onChange: (value: string) => void;
  disabled: boolean;
}) {
  const q = useProjectQuery('runtime-profiles', readProfiles);
  return (
    <label>
      Declared runtime profile (planning only)
      <select
        value={value}
        disabled={disabled || q.loading || !!q.error}
        onChange={(e) => onChange(e.target.value)}
      >
        <option value="">None</option>
        {q.value?.map((p) => (
          <option key={p.id} value={p.id}>
            {p.id} · {p.status}
          </option>
        ))}
      </select>
      {q.error && <span role="alert">Profile registry unavailable</span>}
    </label>
  );
}
function OwnerProposal({
  topic,
  disabled,
  submit,
}: {
  topic: string;
  disabled: boolean;
  submit: (
    rationale: string,
    options: S['ArchitectureOption'][],
    recommended: string,
  ) => Promise<boolean>;
}) {
  const initial = () => ({ label: '', benefit: '', tradeoff: '', runtimeProfileId: '' });
  const [profilesOpen, setProfilesOpen] = useState(false);
  const [rationale, setRationale] = useState('');
  const [options, setOptions] = useState([initial(), initial()]);
  const [recommend, setRecommend] = useState(0);
  function change(
    index: number,
    key: 'label' | 'benefit' | 'tradeoff' | 'runtimeProfileId',
    value: string,
  ) {
    setOptions((old) => old.map((o, i) => (i === index ? { ...o, [key]: value } : o)));
  }
  const valid =
    rationale.trim() &&
    options.every((o) => o.label.trim() && o.benefit.trim() && o.tradeoff.trim());
  async function send(e: FormEvent) {
    e.preventDefault();
    if (!valid || disabled) return;
    const rows = options.map((o, i) => ({
      id: 'option-' + (i + 1),
      label: o.label.trim(),
      benefit: o.benefit.trim(),
      tradeoff: o.tradeoff.trim(),
      runtimeProfileId: o.runtimeProfileId || null,
    }));
    if (await submit(rationale.trim(), rows, rows[recommend].id)) {
      setRationale('');
      setOptions([initial(), initial()]);
      setRecommend(0);
    }
  }
  return (
    <form onSubmit={(e) => void send(e)}>
      <p className="muted">
        Record an owner-authored proposal for {label(topic)}. This is not an approval.
      </p>
      <button type="button" disabled={disabled} onClick={() => setProfilesOpen((x) => !x)}>
        {profilesOpen ? 'Hide' : 'Select'} runtime profiles
      </button>
      <label>
        Rationale
        <textarea
          required
          maxLength={2000}
          rows={3}
          value={rationale}
          disabled={disabled}
          onChange={(e) => setRationale(e.target.value)}
        />
      </label>
      {options.map((o, i) => (
        <fieldset key={i} disabled={disabled}>
          <legend>Alternative {i + 1}</legend>
          <label>
            Label
            <input
              required
              maxLength={100}
              value={o.label}
              onChange={(e) => change(i, 'label', e.target.value)}
            />
          </label>
          <label>
            Benefit
            <textarea
              required
              maxLength={500}
              rows={2}
              value={o.benefit}
              onChange={(e) => change(i, 'benefit', e.target.value)}
            />
          </label>
          <label>
            Tradeoff
            <textarea
              required
              maxLength={500}
              rows={2}
              value={o.tradeoff}
              onChange={(e) => change(i, 'tradeoff', e.target.value)}
            />
          </label>
          {profilesOpen && (
            <RuntimeProfileSelect
              value={o.runtimeProfileId}
              onChange={(value) => change(i, 'runtimeProfileId', value)}
              disabled={disabled}
            />
          )}
          {!profilesOpen && o.runtimeProfileId && <p>Declared profile: {o.runtimeProfileId}</p>}
          <label className="choice-row">
            <input
              type="radio"
              name={'recommend-' + topic}
              checked={recommend === i}
              onChange={() => setRecommend(i)}
            />
            Recommend this alternative
          </label>
        </fieldset>
      ))}
      <button
        type="button"
        disabled={disabled || options.length >= 6}
        onClick={() => setOptions((old) => [...old, initial()])}
      >
        Add alternative
      </button>
      <button className="primary" disabled={disabled || !valid}>
        Save proposal
      </button>
    </form>
  );
}

function PlanDetails({
  plan,
  disabled,
  eligible,
  primary = false,
  approve,
}: {
  plan: Plan;
  disabled: boolean;
  eligible: boolean;
  primary?: boolean;
  approve: () => void;
}) {
  return (
    <article className="planning-card">
      <h3>Implementation plan · revision {plan.revision}</h3>
      <p className="muted">
        {plan.effectiveStatus} · {plan.model}
      </p>
      <p>{plan.outline.summary}</p>
      {plan.outline.tasks.map((task, index) => (
        <details className="plan-task" key={task.id}>
          <summary>
            <strong>
              {index + 1}. {task.title}
            </strong>{' '}
            · {task.acceptanceCriteria.length} acceptance criteria
          </summary>
          <p>{task.description}</p>
          <p className="muted">
            Dependencies: {task.dependsOn.length ? task.dependsOn.join(', ') : 'None'}
          </p>
          <strong>Acceptance criteria</strong>
          <ul>
            {task.acceptanceCriteria.map((c, i) => (
              <li key={i}>{c}</li>
            ))}
          </ul>
        </details>
      ))}
      <h4>Test strategy</h4>
      <ul>
        {plan.outline.testStrategy.map((t, i) => (
          <li key={i}>{t}</li>
        ))}
      </ul>
      <h4>Risks</h4>
      {plan.outline.risks.length ? (
        <ul>
          {plan.outline.risks.map((t, i) => (
            <li key={i}>{t}</li>
          ))}
        </ul>
      ) : (
        <p className="muted">No risks recorded.</p>
      )}
      <details>
        <summary>Identifiers for this plan</summary>
        <p className="digest">Plan: {plan.planSha256}</p>
        <p className="digest">Specification: {plan.specificationSha256}</p>
        <p className="digest">Architecture: {plan.architectureSha256}</p>
      </details>
      {eligible && plan.status === 'Proposed' && (
        <div className="confirmation">
          <p>
            Approve this exact plan revision and hash? Source admission remains a separate
            operation.
          </p>
          <button className={primary ? 'primary' : undefined} disabled={disabled} onClick={approve}>
            Approve implementation plan
          </button>
        </div>
      )}
    </article>
  );
}

export function Planning({
  journey,
  onBusy,
  onConversation,
  onEngineering,
  onQuality,
  knowledgeEnabled,
  onKnowledge,
  requestedFocus,
  entryRevision,
  manualDispatchBlocked = false,
  coordinationPending = false,
}: {
  manualDispatchBlocked?: boolean;
  coordinationPending?: boolean;
  journey: JourneyState;
  onBusy: (busy: boolean) => void;
  onConversation: () => void;
  onEngineering: () => void;
  onQuality: () => void;
  knowledgeEnabled: boolean;
  onKnowledge: () => void;
  requestedFocus?: string;
  entryRevision: number;
}) {
  const interview = useInterview(),
    decisions = useProjectQuery('decisions', readDecisions),
    plan = useProjectQuery('implementation-plan', readPlan);
  const [focus, setFocus] = useState<{ id: string; binding: string | null } | null>(null);
  const [seenEntry, setSeenEntry] = useState(entryRevision);
  const [history, setHistory] = useState<string | null>(null);
  const reload = () => {
    interview.reload();
    decisions.reload();
    plan.reload();
  };
  const action = useOwnerAction(onBusy, reload);
  const readback = (signal: AbortSignal) =>
    Promise.all([
      action.client.interview(action.projectId, signal),
      action.client.decisions(action.projectId, signal),
      action.client.plan(action.projectId, signal),
    ]);
  const spec = interview.value?.specification ?? null;
  const readError = interview.error || decisions.error || plan.error;
  const disabled =
    interview.loading ||
    decisions.loading ||
    plan.loading ||
    !!readError ||
    action.busy ||
    action.uncertain ||
    coordinationPending;
  const ready = spec?.status === 'Approved';
  const latest = decisions.value?.decisions ?? [];
  const currentPlan = plan.value?.plan ?? null;
  const architecture = plan.value?.architecture;
  const topics = [...new Set([...requiredTopics, ...latest.map((d) => d.topic)])];
  const eligiblePlan = !!(
    currentPlan &&
    spec &&
    ready &&
    currentPlan.current &&
    currentPlan.specificationSha256 === spec.sha256 &&
    currentPlan.specificationVersion === spec.version &&
    architecture?.readyForSourceGeneration &&
    architecture.architectureSha256 === currentPlan.architectureSha256
  );
  const pending = latest.filter((d) => d.status === 'Proposed' && currentDecision(d, spec));
  const suggested = planningFocus(spec, latest);
  const binding = spec?.sha256 ?? null;
  const selected =
    requestedFocus ?? (seenEntry === entryRevision && focus ? focus.id : null) ?? suggested;
  const choose = (id: string) => setFocus({ id, binding });
  // Restore once from saved records. Background refresh can update the recommended
  // decision, but must not change a panel the owner is reading or editing.
  useEffect(() => {
    if (requestedFocus) {
      setFocus({ id: requestedFocus, binding });
      setSeenEntry(entryRevision);
    } else if (
      !readError &&
      !interview.loading &&
      !decisions.loading &&
      !plan.loading &&
      interview.value &&
      decisions.value &&
      plan.value
    ) {
      if (seenEntry !== entryRevision) {
        setFocus({ id: suggested, binding });
        setSeenEntry(entryRevision);
      } else setFocus((old) => old ?? { id: suggested, binding });
    }
  }, [
    requestedFocus,
    binding,
    suggested,
    readError,
    interview.loading,
    decisions.loading,
    plan.loading,
    interview.value,
    decisions.value,
    plan.value,
    seenEntry,
    entryRevision,
  ]);
  const review: DecisionAction = (d, kind, option) => {
    if (disabled || !currentDecision(d, spec)) return;
    let next: string | null = null;
    void action
      .run(
        (signal) =>
          action.client.reviewDecision(
            action.projectId,
            d.topic,
            decisionReview(d, kind, option),
            signal,
          ),
        readback,
        ([fresh, choices]) => {
          const matched = choices.decisions.find(
            (item) =>
              item.topic === d.topic &&
              item.revision === d.revision &&
              item.proposalSha256 === d.proposalSha256,
          );
          if (
            !matched ||
            !currentDecision(matched, fresh.specification) ||
            matched.status !== (kind === 'Approve' ? 'Approved' : 'Deferred') ||
            matched.selectedOptionId !== option
          )
            return false;
          next = planningFocus(fresh.specification, choices.decisions);
          return true;
        },
      )
      .then((saved) => {
        if (saved && next)
          setFocus((old) => (!old || old.id === d.topic ? { id: next!, binding } : old));
      });
  };
  function recommend(topic: string, d: Decision | undefined) {
    if (manualDispatchBlocked || disabled || !spec || !ready) return;
    void action.run(
      (signal) =>
        action.client.recommend(
          action.projectId,
          {
            schemaVersion: 1,
            specificationVersion: spec.version,
            specificationSha256: spec.sha256,
            topic,
            expectedRevision: d?.revision ?? 0,
          },
          signal,
        ),
      readback,
    );
  }
  const propose = (
    topic: string,
    d: Decision | undefined,
    rationale: string,
    options: S['ArchitectureOption'][],
    recommendedOptionId: string,
  ) => {
    if (manualDispatchBlocked || disabled || !spec || !ready) return Promise.resolve(false);
    return action.run(
      (signal) =>
        action.client.propose(
          action.projectId,
          {
            schemaVersion: 1,
            specificationVersion: spec.version,
            specificationSha256: spec.sha256,
            topic,
            expectedRevision: d?.revision ?? 0,
            rationale,
            options,
            recommendedOptionId,
          },
          signal,
        ),
      readback,
    );
  };
  const approveSpec = async (s: Specification) => {
    let next: string | null = null;
    const saved = await action.run(
      (signal) =>
        action.client.approveSpecification(
          action.projectId,
          { version: s.version, sha256: s.sha256 },
          signal,
        ),
      readback,
      ([fresh, choices]) => {
        if (
          fresh.specification?.status !== 'Approved' ||
          fresh.specification.version !== s.version ||
          fresh.specification.sha256 !== s.sha256
        )
          return false;
        next = planningFocus(fresh.specification, choices.decisions);
        return true;
      },
    );
    if (saved && next)
      setFocus((old) =>
        !old || old.id === 'specification' ? { id: next!, binding: s.sha256 } : old,
      );
  };
  async function approveCurrentPlan(p: Plan) {
    const saved = await action.run(
      (signal) => action.client.approvePlan(action.projectId, planApproval(p), signal),
      readback,
      ([fresh, choices, planning]) =>
        fresh.specification?.status === 'Approved' &&
        fresh.specification.version === p.specificationVersion &&
        fresh.specification.sha256 === p.specificationSha256 &&
        requiredTopics.every((topic) =>
          choices.decisions.some(
            (d) =>
              d.topic === topic &&
              currentDecision(d, fresh.specification) &&
              d.status === 'Approved',
          ),
        ) &&
        planning.architecture.readyForSourceGeneration &&
        planning.architecture.architectureSha256 === p.architectureSha256 &&
        planning.plan?.current === true &&
        planning.plan.status === 'Approved' &&
        planning.plan.revision === p.revision &&
        planning.plan.planSha256 === p.planSha256,
    );
    if (saved) onEngineering();
  }
  function generate() {
    if (
      manualDispatchBlocked ||
      disabled ||
      !spec ||
      !ready ||
      !architecture?.readyForSourceGeneration ||
      !architecture.architectureSha256
    )
      return;
    void action.run(
      (signal) =>
        action.client.generatePlan(
          action.projectId,
          {
            schemaVersion: 1,
            specificationVersion: spec.version,
            specificationSha256: spec.sha256,
            architectureSha256: architecture.architectureSha256,
            expectedRevision: currentPlan?.revision ?? 0,
          },
          signal,
        ),
      readback,
    );
  }
  const navigate = (id: string) => choose(id);
  return (
    <section className="planning-workroom">
      <div className="section-heading">
        <h2>Architecture & implementation plan</h2>
        <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
          Refresh saved decisions
        </button>
      </div>
      {readError && (
        <p className="error" role="alert">
          {readError} Actions disabled.
        </p>
      )}
      {action.error && (
        <p className="error" role="alert">
          {action.error}
        </p>
      )}
      {action.busy && <p role="status">Waiting for the local Host. No automatic retry.</p>}
      {(!interview.value || !decisions.value || !plan.value) && !readError && (
        <p role="status">Reading saved planning records…</p>
      )}
      <nav className="ef-decision-rail" aria-label="Planning decisions">
        {[
          { id: 'specification', title: 'Requirements', status: spec?.status ?? 'Not drafted' },
          ...topics.map((topic) => ({
            id: topic,
            title: label(topic),
            status: decisionState(
              latest.find((d) => d.topic === topic),
              spec,
            ),
          })),
          {
            id: 'plan',
            title: 'Implementation plan',
            status: currentPlan ? currentPlan.effectiveStatus : 'Not drafted',
          },
        ].map((item) => (
          <button
            key={item.id}
            type="button"
            data-decision-id={item.id}
            disabled={action.busy}
            aria-current={selected === item.id ? 'step' : undefined}
            data-recommended={suggested === item.id}
            onClick={() => choose(item.id)}
          >
            <span>{item.title}</span>
            <small>{item.status}</small>
          </button>
        ))}
      </nav>
      {selected !== suggested && (
        <div className="ef-inspection-note">
          <span>
            Inspecting another decision. The team’s current planning step is{' '}
            {suggested === 'specification'
              ? 'Requirements'
              : suggested === 'plan'
                ? 'Implementation plan'
                : label(suggested)}
            .
          </span>
          <button
            disabled={action.busy}
            className={
              journey.destination === 'planning' && journey.action !== 'refresh'
                ? 'primary'
                : undefined
            }
            onClick={() => choose(suggested)}
          >
            Return to current decision
          </button>
        </div>
      )}
      <details className="decision-inbox" aria-label="Owner decision inbox">
        <summary>Owner decision inbox and engineering review history</summary>
        <p className="muted">Pending decisions for this project, from saved records.</p>
        {!readError && interview.value && decisions.value && plan.value && (
          <>
            {spec?.status === 'Draft' && (
              <button onClick={() => navigate('specification')}>
                Review specification v{spec.version}
              </button>
            )}
            {pending.map((d) => (
              <button key={d.proposalSha256} onClick={() => navigate(d.topic)}>
                Review {label(d.topic)} · r{d.revision}
              </button>
            ))}
            {eligiblePlan && currentPlan?.status === 'Proposed' && (
              <button onClick={() => navigate('plan')}>
                Review implementation plan · r{currentPlan.revision}
              </button>
            )}
            {spec?.status !== 'Draft' &&
              !pending.length &&
              !(eligiblePlan && currentPlan?.status === 'Proposed') && (
                <p>No current approvals awaiting review.</p>
              )}
          </>
        )}
        <EngineeringReviewInbox
          onEngineering={onEngineering}
          onQuality={onQuality}
          disabled={action.busy}
        />
      </details>
      <section
        id="review-specification"
        tabIndex={-1}
        hidden={selected !== 'specification'}
        className="ef-decision-panel"
      >
        <h3>Requirements</h3>
        {spec ? (
          <>
            <p>
              Specification version {spec.version} · {spec.status}
            </p>
            {spec.status === 'Draft' ? (
              <pre className="saved-text">{spec.content}</pre>
            ) : (
              <details>
                <summary>Read saved specification</summary>
                <pre className="saved-text">{spec.content}</pre>
              </details>
            )}
            <SpecificationApproval
              key={spec.sha256}
              spec={spec}
              disabled={disabled}
              onApprove={() => void approveSpec(spec)}
            />
          </>
        ) : (
          <p>No saved specification available.</p>
        )}
        {!ready && (
          <button disabled={action.busy} onClick={onConversation}>
            Return to Product Owner
          </button>
        )}
      </section>
      {topics.map((topic) => {
        const d = latest.find((x) => x.topic === topic);
        return (
          <section
            id={'review-' + topic}
            tabIndex={-1}
            hidden={selected !== topic}
            className="ef-decision-panel"
            key={topic}
          >
            <h3>{label(topic)}</h3>
            {!d && <p className="muted">No saved decision for this topic.</p>}
            {d &&
              (d.status === 'Approved' && currentDecision(d, spec) ? (
                <details>
                  <summary>
                    Approved ·{' '}
                    {d.options.find((o) => o.id === d.selectedOptionId)?.label ??
                      'Choice unavailable'}
                  </summary>
                  <DecisionCard
                    key={d.proposalSha256}
                    decision={d}
                    eligible={true}
                    disabled={disabled}
                    review={review}
                  />
                </details>
              ) : (
                <DecisionCard
                  key={d.proposalSha256}
                  decision={d}
                  eligible={currentDecision(d, spec)}
                  disabled={disabled}
                  primary={journey.action === 'review-architecture' && journey.topic === topic}
                  review={review}
                />
              ))}
            {!manualDispatchBlocked &&
              requiredTopics.some((t) => t === topic) &&
              (d && currentDecision(d, spec) && ['Proposed', 'Approved'].includes(d.status) ? (
                <details>
                  <summary>Request a different recommendation</summary>
                  <button disabled={disabled || !ready} onClick={() => recommend(topic, d)}>
                    Request new recommendation
                  </button>
                </details>
              ) : (
                <button
                  className={
                    journey.action === 'request-architecture' && journey.topic === topic
                      ? 'primary'
                      : undefined
                  }
                  disabled={disabled || !ready}
                  onClick={() => recommend(topic, d)}
                >
                  {d ? 'Request new recommendation' : 'Request recommendation'}
                </button>
              ))}
            {!manualDispatchBlocked && (
              <details>
                <summary>Owner-authored alternative proposal</summary>
                <OwnerProposal
                  key={d?.proposalSha256 ?? topic}
                  topic={topic}
                  disabled={disabled || !ready}
                  submit={(rationale, options, recommended) =>
                    propose(topic, d, rationale, options, recommended)
                  }
                />
              </details>
            )}
            {d && (
              <>
                <button onClick={() => setHistory((old) => (old === topic ? null : topic))}>
                  {history === topic ? 'Hide' : 'View'} decision history
                </button>
                {history === topic && <History topic={topic} />}
              </>
            )}
          </section>
        );
      })}
      {knowledgeEnabled && !manualDispatchBlocked && (
        <details>
          <summary>Optional Knowledge for planning</summary>
          <button disabled={action.busy} onClick={onKnowledge}>
            Select Knowledge for architecture or planning
          </button>
        </details>
      )}
      <section
        id="review-plan"
        tabIndex={-1}
        hidden={selected !== 'plan'}
        className="ef-decision-panel"
      >
        <h3>Technical Lead</h3>
        {architecture && (
          <p>
            Architecture readiness: {architecture.status}
            {architecture.blockingTopics.length
              ? ' · Blocking: ' + architecture.blockingTopics.join(', ')
              : ''}
          </p>
        )}
        {!manualDispatchBlocked &&
          (currentPlan && eligiblePlan ? (
            <details>
              <summary>Generate a different plan revision</summary>
              <button
                disabled={disabled || !ready || !architecture?.readyForSourceGeneration}
                onClick={generate}
              >
                Generate new plan revision
              </button>
            </details>
          ) : (
            <button
              className={journey.action === 'generate-plan' ? 'primary' : undefined}
              disabled={disabled || !ready || !architecture?.readyForSourceGeneration}
              onClick={generate}
            >
              {currentPlan ? 'Generate new plan revision' : 'Generate implementation plan'}
            </button>
          ))}
        {currentPlan && (
          <PlanDetails
            key={currentPlan.planSha256}
            plan={currentPlan}
            eligible={eligiblePlan}
            disabled={disabled}
            primary={journey.action === 'approve-plan'}
            approve={() => void approveCurrentPlan(currentPlan)}
          />
        )}
        {plan.value?.history
          .filter((p) => p.planSha256 !== currentPlan?.planSha256)
          .map((p) => (
            <details key={p.planSha256}>
              <summary>
                Historical plan r{p.revision} · {p.effectiveStatus}
              </summary>
              <PlanDetails plan={p} eligible={false} disabled approve={() => {}} />
            </details>
          ))}
        {eligiblePlan && currentPlan?.status === 'Approved' && (
          <>
            <p className="muted">
              Plan approved. Engineering admission remains a separate explicit operation.
            </p>
            <button disabled={disabled} onClick={onEngineering}>
              Continue to engineering
            </button>
          </>
        )}
      </section>
    </section>
  );
}
