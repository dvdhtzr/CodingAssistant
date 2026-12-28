import { useState, useCallback, useEffect, type FormEvent } from 'react';
import { planningFocus, decisionState } from './collaborationPresentation';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import { SpecificationApproval, useInterview } from './Conversation';
import { StepCard, type Option } from './NextStep';
import { topicTitle } from './journeyPresentation';
import { refusal } from './reviewFlowModel';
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
const label = topicTitle;
type DecisionAction = (
  decision: Decision,
  action: 'Approve' | 'Defer',
  selected: string | null,
) => void;

function OptionCard({
  decision,
  option,
  checked,
  disabled,
  onSelect,
}: {
  decision: Decision;
  option: Decision['options'][number];
  checked: boolean;
  disabled: boolean;
  onSelect: () => void;
}) {
  const recommended = option.id === decision.recommendedOptionId;
  return (
    <div className={'option-card' + (recommended ? ' journey-recommended-option' : '')}>
      <label>
        <input
          type="radio"
          name={'option-' + decision.topic + '-' + decision.revision}
          checked={checked}
          disabled={disabled}
          onChange={onSelect}
        />
        <strong>{option.label}</strong>
        {recommended ? ' · Recommended' : ''}
        {option.id === decision.selectedOptionId ? ' · Your choice' : ''}
      </label>
      <p>
        <strong>Good:</strong> {option.benefit}
      </p>
      <p>
        <strong>Less good:</strong> {option.tradeoff}
      </p>
    </div>
  );
}
function DecisionCard({
  decision,
  eligible,
  disabled,
  review,
}: {
  decision: Decision;
  eligible: boolean;
  disabled: boolean;
  review: DecisionAction;
}) {
  const [selection, setSelection] = useState(
    decision.selectedOptionId ?? decision.recommendedOptionId,
  );
  const canReview = eligible && decision.status === 'Proposed';
  const others = decision.options.filter((o) => o.id !== decision.recommendedOptionId);
  const chosen = decision.options.find((o) => o.id === selection);
  const card = (option: Decision['options'][number]) => (
    <OptionCard
      key={option.id}
      decision={decision}
      option={option}
      checked={selection === option.id}
      disabled={!canReview || disabled}
      onSelect={() => setSelection(option.id)}
    />
  );
  return (
    <>
      {!eligible && <p className="muted">This was for other requirements and no longer counts.</p>}
      <p className="saved-text">{decision.rationale}</p>
      {decision.options.filter((o) => o.id === decision.recommendedOptionId).map(card)}
      {others.length > 0 && (
        <details>
          <summary>
            Other options ({others.length})
            {selection !== decision.recommendedOptionId ? ' · You chose: ' + chosen?.label : ''}
          </summary>
          {others.map(card)}
        </details>
      )}
      {canReview && (
        <button
          className="primary"
          disabled={disabled || !chosen}
          onClick={() => review(decision, 'Approve', selection)}
        >
          Approve: {chosen?.label ?? 'nothing chosen'}
        </button>
      )}
      <details>
        <summary>
          {canReview ? 'Show exactly what this click approves' : 'Show the exact fingerprint'}
        </summary>
        <p>
          {label(decision.topic)}, recommendation {decision.revision} · {decision.effectiveStatus}
          {chosen?.runtimeProfileId ? ' · Profile ' + chosen.runtimeProfileId : ''}. It starts no
          code.
        </p>
        <p className="digest">{decision.proposalSha256}</p>
      </details>
    </>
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
      {query.loading && <p role="status">Reading the earlier recommendations…</p>}
      {query.value?.decisions.map((d) => (
        <details key={d.proposalSha256}>
          <summary>
            Recommendation {d.revision} · {d.effectiveStatus}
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
      Runtime profile (only for planning)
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
        Write down the options yourself. After saving, you still choose and approve one.
      </p>
      <button type="button" disabled={disabled} onClick={() => setProfilesOpen((x) => !x)}>
        {profilesOpen ? 'Hide' : 'Show'} runtime profiles
      </button>
      <label>
        Why this choice matters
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
          <legend>Option {i + 1}</legend>
          <label>
            Name
            <input
              required
              maxLength={100}
              value={o.label}
              onChange={(e) => change(i, 'label', e.target.value)}
            />
          </label>
          <label>
            Good
            <textarea
              required
              maxLength={500}
              rows={2}
              value={o.benefit}
              onChange={(e) => change(i, 'benefit', e.target.value)}
            />
          </label>
          <label>
            Less good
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
          {!profilesOpen && o.runtimeProfileId && <p>Profile: {o.runtimeProfileId}</p>}
          <label className="choice-row">
            <input
              type="radio"
              name={'recommend-' + topic}
              checked={recommend === i}
              onChange={() => setRecommend(i)}
            />
            This is the one I recommend
          </label>
        </fieldset>
      ))}
      <button
        type="button"
        disabled={disabled || options.length >= 6}
        onClick={() => setOptions((old) => [...old, initial()])}
      >
        Add an option
      </button>
      <button type="submit" className="primary" disabled={disabled || !valid}>
        Save these options
      </button>
    </form>
  );
}

function PlanDetails({ plan }: { plan: Plan }) {
  return (
    <>
      <p>{plan.outline.summary}</p>
      {plan.outline.tasks.map((task, index) => (
        <details className="plan-task" key={task.id}>
          <summary>
            <strong>
              {index + 1}. {task.title}
            </strong>{' '}
            · {task.acceptanceCriteria.length}{' '}
            {task.acceptanceCriteria.length === 1 ? 'check' : 'checks'}
          </summary>
          <p>{task.description}</p>
          <p className="muted">
            {task.dependsOn.length ? 'After: ' + task.dependsOn.join(', ') : 'Needs no other task.'}
          </p>
          <strong>It is right when</strong>
          <ul>
            {task.acceptanceCriteria.map((c, i) => (
              <li key={i}>{c}</li>
            ))}
          </ul>
        </details>
      ))}
      <details>
        <summary>
          Tests and risks ({plan.outline.testStrategy.length + plan.outline.risks.length})
        </summary>
        <h4>How it will be tested</h4>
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
          <p className="muted">None written down.</p>
        )}
      </details>
    </>
  );
}
const PlanFingerprints = ({ plan }: { plan: Plan }) => (
  <details>
    <summary>
      {plan.status === 'Proposed'
        ? 'Show exactly what this click approves'
        : 'Show the exact fingerprints'}
    </summary>
    <p>
      Plan revision {plan.revision} · {plan.effectiveStatus} · written by {plan.model}. Approving it
      does not start the writing of code.
    </p>
    <p className="digest">Plan: {plan.planSha256}</p>
    <p className="digest">Requirements: {plan.specificationSha256}</p>
    <p className="digest">Choices: {plan.architectureSha256}</p>
  </details>
);

export function Planning({
  onBusy,
  onConversation,
  onEngineering,
  knowledgeEnabled,
  onKnowledge,
  requestedFocus,
  entryRevision,
  manualDispatchBlocked = false,
  coordinationPending = false,
}: {
  manualDispatchBlocked?: boolean;
  coordinationPending?: boolean;
  onBusy: (busy: boolean) => void;
  onConversation: () => void;
  onEngineering: () => void;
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
  // What the owner opened next to a decision, and what they are about to replace.
  const [opened, setOpened] = useState<{ topic: string; what: 'own' | 'history' } | null>(null);
  const [again, setAgain] = useState<string | null>(null);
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
  const stepName = (id: string) =>
    id === 'specification' ? 'Requirements' : id === 'plan' ? 'Plan' : label(id);
  const stateName: Record<string, string> = {
    Approved: 'Approved',
    Proposed: 'Your decision',
    Draft: 'Your decision',
    Deferred: 'Put off',
    'Not requested': 'Not started',
    'Not drafted': 'Not started',
    'Historical / stale': 'Out of date',
    Superseded: 'Out of date',
  };
  const back: Option[] =
    selected !== suggested
      ? [
          {
            label: 'Go to the current step',
            note: 'To: ' + stepName(suggested),
            disabled: action.busy,
            run: () => choose(suggested),
          },
        ]
      : [];
  const knowledge: Option[] =
    knowledgeEnabled && !manualDispatchBlocked
      ? [
          {
            label: 'Use background knowledge',
            note: 'Optional. Selects saved documents for this step.',
            disabled: action.busy,
            run: onKnowledge,
          },
        ]
      : [];
  const goBack: Option = {
    label: 'Go back',
    note: 'Keep what you approved.',
    run: () => setAgain(null),
  };
  const reading = (!interview.value || !decisions.value || !plan.value) && !readError;
  const working = action.busy && (
    <p role="status">The local model or the app is working. This can take a few minutes.</p>
  );
  const planApproved = eligiblePlan && currentPlan?.status === 'Approved';
  const canPlan = !!ready && !!architecture?.readyForSourceGeneration;
  const replacingPlan = planApproved && again === currentPlan?.planSha256;
  return (
    <section className="quality planning-workroom">
      {readError && (
        <p className="error" role="alert">
          {readError} Nothing can be changed until it is read.
        </p>
      )}
      {action.error && (
        <p className="error" role="alert">
          {refusal(action.error)}
        </p>
      )}
      {reading && <p role="status">Reading the saved choices and plan…</p>}
      <nav className="ef-decision-rail" aria-label="Planning decisions">
        {[
          { id: 'specification', status: spec?.status ?? 'Not drafted' },
          ...topics.map((topic) => ({
            id: topic,
            status: decisionState(
              latest.find((d) => d.topic === topic),
              spec,
            ),
          })),
          { id: 'plan', status: currentPlan ? currentPlan.effectiveStatus : 'Not drafted' },
        ].map((item) => (
          <button
            key={item.id}
            type="button"
            data-decision-id={item.id}
            disabled={action.busy}
            aria-current={selected === item.id ? 'step' : undefined}
            onClick={() => choose(item.id)}
          >
            <strong>{stepName(item.id)}</strong>
            <small>{stateName[item.status] ?? item.status}</small>
          </button>
        ))}
      </nav>
      <div id="review-specification" tabIndex={-1} hidden={selected !== 'specification'}>
        <StepCard
          eyebrow={back.length ? 'You are looking at' : 'Next step'}
          title={
            !spec
              ? 'There are no requirements yet'
              : spec.status === 'Draft'
                ? 'Are these requirements right?'
                : spec.status === 'Approved'
                  ? 'The requirements are approved'
                  : 'These requirements no longer count'
          }
          body={
            !spec
              ? 'First answer the questions of the Product Owner.'
              : spec.status === 'Draft'
                ? 'They say what will be built. Nothing starts until you approve them.'
                : undefined
          }
          options={[
            ...back,
            ...(spec?.status === 'Draft'
              ? [
                  {
                    label: 'Change the requirements',
                    note: 'Goes back to the questions.',
                    disabled: action.busy,
                    run: onConversation,
                  },
                ]
              : []),
          ]}
        >
          {working}
          {spec &&
            (spec.status === 'Draft' ? (
              <pre className="saved-text">{spec.content}</pre>
            ) : (
              <details>
                <summary>Read the requirements</summary>
                <pre className="saved-text">{spec.content}</pre>
              </details>
            ))}
          {spec && (
            <SpecificationApproval
              key={spec.sha256}
              spec={spec}
              disabled={disabled}
              onApprove={() => void approveSpec(spec)}
            />
          )}
          {!ready && spec?.status !== 'Draft' && (
            <button className="primary" disabled={action.busy} onClick={onConversation}>
              Go to the questions
            </button>
          )}
        </StepCard>
      </div>
      {topics.map((topic) => {
        const d = latest.find((x) => x.topic === topic);
        const current = !!d && currentDecision(d, spec);
        const approved = current && d.status === 'Approved';
        const proposed = current && d.status === 'Proposed';
        const canAsk = !manualDispatchBlocked && requiredTopics.some((t) => t === topic);
        const what = opened?.topic === topic ? opened.what : null;
        const replacing = approved && again === d.proposalSha256;
        const toggle = (next: 'own' | 'history') =>
          setOpened(what === next ? null : { topic, what: next });
        const options: Option[] = replacing
          ? [goBack]
          : [
              ...back,
              ...(canAsk && (approved || proposed)
                ? [
                    {
                      label: 'Ask for another recommendation',
                      note: approved
                        ? 'Replaces your approved choice. You can still go back.'
                        : 'Replaces this recommendation.',
                      disabled: disabled || !ready,
                      run: () => (approved ? setAgain(d.proposalSha256) : recommend(topic, d)),
                    },
                  ]
                : []),
              ...(!manualDispatchBlocked
                ? [
                    {
                      label: what === 'own' ? 'Hide my own options' : 'Write my own options',
                      note: 'If you want something else than what is recommended.',
                      run: () => toggle('own'),
                    },
                  ]
                : []),
              ...(proposed
                ? [
                    {
                      label: 'Decide later',
                      note: 'Puts this recommendation aside. The project waits, and you ask for a new one later.',
                      disabled,
                      run: () => review(d, 'Defer', null),
                    },
                  ]
                : []),
              ...(d
                ? [
                    {
                      label:
                        what === 'history' ? 'Hide earlier versions' : 'Look at earlier versions',
                      note: 'Every recommendation for this choice.',
                      run: () => toggle('history'),
                    },
                  ]
                : []),
              ...(ready && !approved ? knowledge : []),
            ];
        const question =
          topic === 'technology-stack'
            ? 'Which technology should be used?'
            : topic === 'architecture-style'
              ? 'How should the code be structured?'
              : 'Your choice: ' + label(topic);
        return (
          <div id={'review-' + topic} tabIndex={-1} hidden={selected !== topic} key={topic}>
            <StepCard
              eyebrow={replacing ? 'Your choice' : back.length ? 'You are looking at' : 'Next step'}
              title={
                replacing
                  ? 'Replace your approved choice?'
                  : approved
                    ? label(topic) +
                      ': ' +
                      (d.options.find((o) => o.id === d.selectedOptionId)?.label ??
                        'choice not available')
                    : question
              }
              body={
                replacing
                  ? 'The Solution Architect makes a new recommendation. Your choice no longer counts then, and neither does the plan that belongs to it.'
                  : approved
                    ? 'You approved this choice.'
                    : proposed
                      ? 'This is what the Solution Architect recommends. You decide.'
                      : !ready
                        ? 'First approve the requirements.'
                        : canAsk
                          ? 'The Solution Architect reads your requirements and recommends something. A model on this computer does this.'
                          : 'The team goes on by itself and prepares this recommendation.'
              }
              options={options}
            >
              {working}
              {canAsk && (replacing || (!approved && !proposed)) && (
                <button
                  className="primary"
                  disabled={disabled || !ready}
                  onClick={() => {
                    setAgain(null);
                    recommend(topic, d);
                  }}
                >
                  {replacing ? 'Ask for a new recommendation' : 'Ask for a recommendation'}
                </button>
              )}
              {d &&
                !replacing &&
                (approved ? (
                  <details>
                    <summary>Read the options again</summary>
                    <DecisionCard
                      key={d.proposalSha256}
                      decision={d}
                      eligible
                      disabled={disabled}
                      review={review}
                    />
                  </details>
                ) : (
                  <DecisionCard
                    key={d.proposalSha256}
                    decision={d}
                    eligible={current}
                    disabled={disabled}
                    review={review}
                  />
                ))}
              {!manualDispatchBlocked && (
                <div hidden={what !== 'own'}>
                  <h4>My own options</h4>
                  <OwnerProposal
                    key={d?.proposalSha256 ?? topic}
                    topic={topic}
                    disabled={disabled || !ready}
                    submit={(rationale, options, recommended) =>
                      propose(topic, d, rationale, options, recommended)
                    }
                  />
                </div>
              )}
              {what === 'history' && <History topic={topic} />}
            </StepCard>
          </div>
        );
      })}
      <div id="review-plan" tabIndex={-1} hidden={selected !== 'plan'}>
        <StepCard
          eyebrow={replacingPlan ? 'Your choice' : back.length ? 'You are looking at' : 'Next step'}
          title={
            replacingPlan
              ? 'Replace the approved plan?'
              : planApproved
                ? 'The plan is approved'
                : eligiblePlan && currentPlan?.status === 'Proposed'
                  ? 'Is this plan right?'
                  : 'Write the plan'
          }
          body={
            replacingPlan
              ? 'The Technical Lead writes a new plan. The approved plan no longer counts then. Code that was written for it stays saved.'
              : planApproved
                ? 'The Software Engineer can write the code. That starts only when you say so on the next page.'
                : eligiblePlan && currentPlan?.status === 'Proposed'
                  ? `${currentPlan.outline.tasks.length} ${currentPlan.outline.tasks.length === 1 ? 'task' : 'tasks'}. Open a task to see how it will be checked.`
                  : !canPlan
                    ? 'First approve the requirements and both choices.'
                    : manualDispatchBlocked
                      ? 'The team goes on by itself and prepares the plan.'
                      : 'The Technical Lead divides the work into small tasks. A model on this computer does this.'
          }
          options={
            replacingPlan
              ? [goBack]
              : [
                  ...back,
                  ...(eligiblePlan && currentPlan && !manualDispatchBlocked
                    ? [
                        {
                          label: 'Ask for another plan',
                          note: planApproved
                            ? 'Replaces the approved plan. You can still go back.'
                            : 'Replaces this plan.',
                          disabled: disabled || !canPlan,
                          run: () => (planApproved ? setAgain(currentPlan.planSha256) : generate()),
                        },
                      ]
                    : []),
                  ...(canPlan && !planApproved ? knowledge : []),
                ]
          }
        >
          {working}
          {!manualDispatchBlocked && (replacingPlan || !eligiblePlan) && (
            <button
              className="primary"
              disabled={disabled || !canPlan}
              onClick={() => {
                setAgain(null);
                generate();
              }}
            >
              {currentPlan ? 'Write a new plan' : 'Write the plan'}
            </button>
          )}
          {planApproved && !replacingPlan && (
            <button className="primary" disabled={disabled} onClick={onEngineering}>
              Go to Engineering
            </button>
          )}
          {currentPlan && !replacingPlan && (
            <>
              {!eligiblePlan && (
                <p className="muted">
                  The plan below was for other requirements or choices and no longer counts.
                </p>
              )}
              <PlanDetails key={currentPlan.planSha256} plan={currentPlan} />
              {eligiblePlan && currentPlan.status === 'Proposed' && (
                <button
                  className="primary"
                  disabled={disabled}
                  onClick={() => void approveCurrentPlan(currentPlan)}
                >
                  Approve the plan
                </button>
              )}
              <PlanFingerprints plan={currentPlan} />
            </>
          )}
          {plan.value?.history
            .filter((p) => p.planSha256 !== currentPlan?.planSha256)
            .map((p) => (
              <details key={p.planSha256}>
                <summary>
                  Earlier plan {p.revision} · {p.effectiveStatus}
                </summary>
                <PlanDetails plan={p} />
              </details>
            ))}
        </StepCard>
      </div>
      <details className="quality-fold">
        <summary>
          Details <small>Refresh</small>
        </summary>
        <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
          Refresh the choices and plan
        </button>
      </details>
    </section>
  );
}
