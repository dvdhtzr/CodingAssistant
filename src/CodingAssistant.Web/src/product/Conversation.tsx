import type { JourneyState } from './journeyModel';
import { useState, type FormEvent } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { composeAnswer, type Message, type Specification } from './planningModel';
import { useOwnerAction } from './ownerAction';
import { conversationFocus } from './collaborationPresentation';

export const readInterview = (client: ProductClient, id: string, signal: AbortSignal) =>
  client.interview(id, signal);
export function useInterview() {
  return useProjectQuery('interview', readInterview);
}

export function SpecificationApproval({
  spec,
  disabled,
  primary = false,
  onApprove,
}: {
  spec: Specification;
  disabled: boolean;
  primary?: boolean;
  onApprove: () => void;
}) {
  return (
    <div className="decision-actions">
      <p className="muted">
        Version {spec.version} · {spec.status} · {spec.model}
      </p>
      <details>
        <summary>Exact specification binding</summary>
        <code className="digest">{spec.sha256}</code>
      </details>
      {spec.status === 'Draft' && (
        <div className="confirmation">
          <p>
            Approve this exact saved specification version only. This is requirements approval, not
            execution permission.
          </p>
          <button
            className={primary ? 'primary' : undefined}
            disabled={disabled}
            onClick={onApprove}
          >
            Approve specification
          </button>
        </div>
      )}
    </div>
  );
}

function Composer({
  message,
  final,
  disabled,
  primary,
  submit,
}: {
  message: Message;
  final: boolean;
  disabled: boolean;
  primary: boolean;
  submit: (answer: string) => Promise<boolean>;
}) {
  const [selected, setSelected] = useState<string[]>([]);
  const [custom, setCustom] = useState('');
  const choice = message.choice;
  let answer = '';
  try {
    answer = composeAnswer(choice, selected, custom);
  } catch {
    /* Empty/invalid input is not submitted. */
  }
  function toggle(option: string) {
    setSelected((old) =>
      choice?.kind === 'single'
        ? [option]
        : old.includes(option)
          ? old.filter((s) => s !== option)
          : [...old, option],
    );
  }
  async function send(e: FormEvent) {
    e.preventDefault();
    if (!disabled && answer && (await submit(answer))) {
      setCustom('');
      setSelected([]);
    }
  }
  return (
    <form className="answer-composer ef-composer" onSubmit={(e) => void send(e)}>
      {choice && (
        <fieldset disabled={disabled}>
          <legend>
            {choice.kind === 'multiple' ? 'Select one or more' : 'Select one'} (or enter your own
            answer)
          </legend>
          {choice.options.map((option, index) => (
            <label className="choice-row" key={index}>
              <input
                type={choice.kind === 'multiple' ? 'checkbox' : 'radio'}
                name={'answer-' + message.sequence}
                checked={selected.includes(option)}
                onChange={() => toggle(option)}
              />
              {option}
            </label>
          ))}
          {selected.length > 0 && (
            <button type="button" onClick={() => setSelected([])}>
              Clear selections
            </button>
          )}
        </fieldset>
      )}
      <label htmlFor="custom-answer">
        {choice ? 'Custom answer or additional details' : 'Your answer'}
      </label>
      <textarea
        id="custom-answer"
        value={custom}
        onChange={(e) => setCustom(e.target.value)}
        rows={3}
        maxLength={2400}
        disabled={disabled}
      />
      <button className={primary ? 'primary' : undefined} disabled={disabled || !answer}>
        {final ? 'Save final answer' : 'Send answer'}
      </button>
      {final && (
        <p className="muted">
          The Host acknowledges the final answer without another model question.
        </p>
      )}
    </form>
  );
}

export function Conversation({
  journey,
  onBusy,
  onPlanning,
  knowledgeEnabled,
  onKnowledge,
  manualDispatchBlocked = false,
  coordinationPending = false,
}: {
  manualDispatchBlocked?: boolean;
  coordinationPending?: boolean;
  journey: JourneyState;
  onBusy: (busy: boolean) => void;
  onPlanning: () => void;
  knowledgeEnabled: boolean;
  onKnowledge: () => void;
}) {
  const query = useInterview();
  const [inspectConversation, setInspectConversation] = useState(false);
  const action = useOwnerAction(onBusy, query.reload);
  const readback = (signal: AbortSignal) => action.client.interview(action.projectId, signal);
  const interview = query.value;
  const disabled =
    query.loading || !!query.error || action.busy || action.uncertain || coordinationPending;
  if (!interview)
    return (
      <section>
        <h2>Product Owner</h2>
        <p role={query.error ? 'alert' : 'status'}>
          {query.error ?? 'Reading saved conversation…'}
        </p>
        {query.error && <button onClick={query.reload}>Retry</button>}
      </section>
    );
  const last = interview.messages.at(-1);
  const answers = interview.messages.filter((m) => m.role === 'owner').length;
  const focus = conversationFocus(
    interview.specification,
    interview.readyForSpecification,
    answers,
    journey,
  );
  const submit = (message: string | null) =>
    action.run(
      (signal) =>
        action.client.interviewTurn(
          action.projectId,
          { expectedSequence: interview.lastSequence, message, model: interview.model },
          signal,
        ),
      readback,
    );
  const draft = () =>
    manualDispatchBlocked
      ? Promise.resolve(false)
      : action.run(
          (signal) =>
            action.client.draftSpecification(
              action.projectId,
              { expectedSequence: interview.lastSequence, model: interview.model },
              signal,
            ),
          readback,
        );
  const approve = async (spec: Specification) => {
    const saved = await action.run(
      (signal) =>
        action.client.approveSpecification(
          action.projectId,
          { version: spec.version, sha256: spec.sha256 },
          signal,
        ),
      readback,
      (fresh) =>
        fresh.specification?.status === 'Approved' &&
        fresh.specification.version === spec.version &&
        fresh.specification.sha256 === spec.sha256,
    );
    if (saved) onPlanning();
  };
  return (
    <section className="conversation" id="journey-conversation" tabIndex={-1}>
      <div className="section-heading">
        <h2>Product Owner</h2>
        <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
          Refresh saved conversation
        </button>
      </div>
      <p className="muted">
        {interview.model
          ? 'Pinned local model: ' + interview.model
          : 'Uses the configured local Product Owner model.'}{' '}
        · {answers} saved owner answers
      </p>
      {query.error && (
        <p role="alert" className="error">
          {query.error} Actions disabled until refreshed.
        </p>
      )}
      {action.error && (
        <p role="alert" className="error">
          {action.error}
        </p>
      )}
      {action.busy && <p role="status">Waiting for the local Host. No automatic retry.</p>}
      {!last ? (
        <div className="next-step">
          <p>Begin discovery with the Product Owner. This requests one local-model turn.</p>
          <button
            className={journey.action === 'begin-discovery' ? 'primary' : undefined}
            disabled={disabled}
            onClick={() => void submit(null)}
          >
            Begin discovery
          </button>
        </div>
      ) : (
        <>
          {interview.messages.length > 1 && (
            <details className="conversation-history">
              <summary>Earlier conversation ({interview.messages.length - 1})</summary>
              {interview.messages.slice(0, -1).map((m) => (
                <article key={m.sequence} className={'message ' + m.role}>
                  <strong>{m.role === 'owner' ? 'You' : 'Product Owner'}</strong>
                  <p>{m.content}</p>
                </article>
              ))}
            </details>
          )}
          {focus !== 'question' && (
            <button
              className="ef-history-toggle"
              aria-expanded={inspectConversation}
              onClick={() => setInspectConversation((v) => !v)}
            >
              {inspectConversation ? 'Hide' : 'Inspect'} latest conversation
            </button>
          )}
          <article
            className={'message ' + (last.role === 'owner' ? 'owner' : 'assistant')}
            hidden={focus !== 'question' && !inspectConversation}
          >
            <strong>{last.role === 'owner' ? 'You' : 'Product Owner'}</strong>
            <p>{last.content}</p>
          </article>
          {answers < 13 && last.role === 'assistant' && (
            <div hidden={focus !== 'question' && !inspectConversation}>
              <Composer
                key={last.sequence}
                message={last}
                final={interview.nextTurnIsFinalAnswer}
                disabled={disabled}
                primary={journey.action === 'answer-question'}
                submit={submit}
              />
            </div>
          )}
          {interview.readyForSpecification && answers > 0 && (
            <div className="next-step ef-requirements-draft">
              <h2>Requirements</h2>
              <p>
                {manualDispatchBlocked
                  ? 'Host coordination prepares the requirements when eligible. Review the saved specification before approval.'
                  : 'Draft the specification from this saved conversation. Review it before approving.'}
              </p>
              {!manualDispatchBlocked &&
                (interview.specification && interview.specification.status !== 'Superseded' ? (
                  <details>
                    <summary>Revise the saved requirements</summary>
                    <button disabled={disabled} onClick={() => void draft()}>
                      Draft new specification version
                    </button>
                  </details>
                ) : (
                  <button
                    className={journey.action === 'draft-specification' ? 'primary' : undefined}
                    disabled={disabled}
                    onClick={() => void draft()}
                  >
                    {interview.specification
                      ? 'Draft new specification version'
                      : 'Draft specification'}
                  </button>
                ))}
              {knowledgeEnabled && !manualDispatchBlocked && (
                <details>
                  <summary>Optional Knowledge for requirements</summary>
                  <button disabled={action.busy} onClick={onKnowledge}>
                    Select Knowledge for requirements drafting
                  </button>
                </details>
              )}
            </div>
          )}
        </>
      )}
      {interview.specification && (
        <section className="next-step ef-specification" id="journey-specification" tabIndex={-1}>
          <h2>Saved specification</h2>
          {interview.specification.status === 'Draft' ? (
            <pre className="saved-text">{interview.specification.content}</pre>
          ) : (
            <details>
              <summary>Read saved specification</summary>
              <pre className="saved-text">{interview.specification.content}</pre>
            </details>
          )}
          <SpecificationApproval
            key={interview.specification.sha256}
            spec={interview.specification}
            disabled={disabled}
            primary={journey.action === 'approve-specification'}
            onApprove={() => void approve(interview.specification!)}
          />
          {interview.specification.status === 'Approved' && (
            <button disabled={disabled} onClick={onPlanning}>
              Continue to architecture
            </button>
          )}
          {interview.specification.status === 'Superseded' && (
            <p className="muted">Superseded requirements cannot authorize current planning.</p>
          )}
        </section>
      )}
    </section>
  );
}
