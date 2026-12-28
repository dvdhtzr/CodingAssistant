import type { JourneyState } from './journeyModel';
import { useState, type FormEvent } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { composeAnswer, type Message, type Specification } from './planningModel';
import { useOwnerAction } from './ownerAction';
import { conversationFocus } from './collaborationPresentation';
import { StepCard, type Option } from './NextStep';
import { refusal } from './reviewFlowModel';

export const readInterview = (client: ProductClient, id: string, signal: AbortSignal) =>
  client.interview(id, signal);
export function useInterview() {
  return useProjectQuery('interview', readInterview);
}

/** The one approval of the requirements, for exactly the version on screen. */
export function SpecificationApproval({
  spec,
  disabled,
  onApprove,
}: {
  spec: Specification;
  disabled: boolean;
  onApprove: () => void;
}) {
  return (
    <>
      {spec.status === 'Draft' && (
        <button className="primary" disabled={disabled} onClick={onApprove}>
          Approve the requirements
        </button>
      )}
      <details>
        <summary>
          {spec.status === 'Draft'
            ? 'Show exactly what this click approves'
            : 'Show the exact fingerprint'}
        </summary>
        <p>
          Version {spec.version} of the requirements, written by {spec.model}. It approves no code.
        </p>
        <p className="digest">{spec.sha256}</p>
      </details>
    </>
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
            {choice.kind === 'multiple' ? 'Choose one or more' : 'Choose one'}, or write your own
            answer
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
              Clear my choice
            </button>
          )}
        </fieldset>
      )}
      <label htmlFor="custom-answer">
        {choice ? 'Your own answer, or more details' : 'Your answer'}
      </label>
      <textarea
        id="custom-answer"
        value={custom}
        onChange={(e) => setCustom(e.target.value)}
        rows={3}
        maxLength={2400}
        disabled={disabled}
      />
      <button
        type="submit"
        className={primary ? 'primary' : undefined}
        disabled={disabled || !answer}
      >
        {final ? 'Send last answer' : 'Send answer'}
      </button>
      {final && (
        <p className="muted">
          This is the last question. After it, the requirements can be written.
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
  const [more, setMore] = useState(false);
  // Replacing approved requirements is a separate step, only for the version on screen.
  const [again, setAgain] = useState<string | null>(null);
  const action = useOwnerAction(onBusy, query.reload);
  const readback = (signal: AbortSignal) => action.client.interview(action.projectId, signal);
  const interview = query.value;
  const disabled =
    query.loading || !!query.error || action.busy || action.uncertain || coordinationPending;
  if (!interview)
    return (
      <section>
        <p role={query.error ? 'alert' : 'status'}>
          {query.error ?? 'Reading the saved conversation…'}
        </p>
        {query.error && <button onClick={query.reload}>Try again</button>}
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
  const spec = interview.specification;
  const canDraft = interview.readyForSpecification && answers > 0;
  const canAnswer = answers < 13 && last?.role === 'assistant';
  const replacing = !!spec && spec.status === 'Approved' && again === spec.sha256;
  const step = replacing
    ? {
        title: 'Write the requirements again?',
        body: 'This makes a new version. The approved requirements no longer count then, and neither do the choices and the plan that belong to them. You approve each of them again.',
      }
    : !last
      ? {
          title: 'Start with a few questions',
          body: 'The Product Owner asks what you want to build. You answer in your own words. A model on this computer writes the questions.',
        }
      : focus === 'specification' && spec
        ? spec.status === 'Draft'
          ? {
              title: 'Are these requirements right?',
              body: 'They say what will be built. Nothing starts until you approve them, and approving them does not start any code.',
            }
          : {
              title: 'The requirements are approved',
              body: ['architecture', 'plan'].includes(journey.stage)
                ? 'The next step is to choose how it is built.'
                : 'This page is finished. The Overview shows where the project is now.',
            }
        : focus === 'draft'
          ? {
              title: 'Ready to write the requirements',
              body: manualDispatchBlocked
                ? 'The team goes on by itself and writes them. You read and approve them after that.'
                : 'The Product Owner knows enough. You read and approve the requirements before anything is built.',
            }
          : canAnswer
            ? {
                title: 'Answer the Product Owner',
                body: answers
                  ? answers + (answers === 1 ? ' answer' : ' answers') + ' saved so far.'
                  : 'Your answers decide what will be built.',
              }
            : {
                title: 'The Product Owner is not ready yet',
                body: 'There is no new question and no requirements. Refresh the page to read the saved state again.',
              };
  const showConversation = focus === 'question' || more;
  const options: Option[] = [];
  if (last && focus !== 'question') {
    if (focus === 'specification' && canDraft && !manualDispatchBlocked)
      options.push({
        label: 'Write the requirements again',
        note:
          spec?.status === 'Approved'
            ? 'Replaces the approved version. You can still go back.'
            : 'Makes a new version from your answers.',
        disabled,
        run: () => (spec?.status === 'Approved' ? setAgain(spec.sha256) : void draft()),
      });
    options.push({
      label: more ? 'Hide the conversation' : canAnswer ? 'Add something' : 'Read the conversation',
      note: more
        ? 'What you typed is kept.'
        : canAnswer
          ? 'Opens the conversation, so you can say more.'
          : 'Shows the last message.',
      run: () => setMore((v) => !v),
    });
  }
  if (last && canDraft && knowledgeEnabled && !manualDispatchBlocked && spec?.status !== 'Approved')
    options.push({
      label: 'Use background knowledge',
      note: 'Optional. Selects saved documents for writing the requirements.',
      disabled: action.busy,
      run: onKnowledge,
    });
  return (
    <section className="quality conversation">
      {query.error && (
        <p role="alert" className="error">
          {query.error} Nothing can be sent until it is read.
        </p>
      )}
      {action.error && (
        <p role="alert" className="error">
          {refusal(action.error)}
        </p>
      )}
      <StepCard
        id="journey-conversation"
        eyebrow={replacing ? 'Your choice' : 'Next step'}
        title={step.title}
        body={step.body}
        options={
          replacing
            ? [
                {
                  label: 'Go back',
                  note: 'Keep the approved requirements.',
                  run: () => setAgain(null),
                },
              ]
            : options
        }
      >
        {action.busy && (
          <p role="status">The local model is working. This can take a few minutes.</p>
        )}
        {!last && (
          <button className="primary" disabled={disabled} onClick={() => void submit(null)}>
            Start the questions
          </button>
        )}
        {replacing && (
          <button
            className="primary"
            disabled={disabled}
            onClick={() => {
              setAgain(null);
              void draft();
            }}
          >
            Write a new version
          </button>
        )}
        {last && (
          <div hidden={!showConversation || replacing}>
            {interview.messages.length > 1 && (
              <details className="conversation-history">
                <summary>Earlier messages ({interview.messages.length - 1})</summary>
                {interview.messages.slice(0, -1).map((m) => (
                  <article key={m.sequence} className={'message ' + m.role}>
                    <strong>{m.role === 'owner' ? 'You' : 'Product Owner'}</strong>
                    <p>{m.content}</p>
                  </article>
                ))}
              </details>
            )}
            <article className={'message ' + (last.role === 'owner' ? 'owner' : 'assistant')}>
              <strong>{last.role === 'owner' ? 'You' : 'Product Owner'}</strong>
              <p>{last.content}</p>
            </article>
            {canAnswer && (
              <Composer
                key={last.sequence}
                message={last}
                final={interview.nextTurnIsFinalAnswer}
                disabled={disabled}
                primary={focus === 'question'}
                submit={submit}
              />
            )}
          </div>
        )}
        {last && focus === 'draft' && !manualDispatchBlocked && (
          <button className="primary" disabled={disabled} onClick={() => void draft()}>
            Write the requirements
          </button>
        )}
        {last && focus === 'question' && !canAnswer && (
          <button
            className="primary"
            disabled={action.busy}
            onClick={() => void action.reconcile(readback)}
          >
            Refresh
          </button>
        )}
        {spec && focus === 'specification' && !replacing && (
          <div>
            {spec.status === 'Draft' ? (
              <pre className="saved-text">{spec.content}</pre>
            ) : (
              <>
                <button className="primary" disabled={disabled} onClick={onPlanning}>
                  Go to choices and plan
                </button>
                <details>
                  <summary>Read the requirements</summary>
                  <pre className="saved-text">{spec.content}</pre>
                </details>
              </>
            )}
            <SpecificationApproval
              key={spec.sha256}
              spec={spec}
              disabled={disabled}
              onApprove={() => void approve(spec)}
            />
          </div>
        )}
      </StepCard>
      <details className="quality-fold">
        <summary>
          Details <small>Model, version and refresh</small>
        </summary>
        <p>
          {interview.model ? 'Local model: ' + interview.model : 'Uses the local model from Team.'}{' '}
          · {answers} saved answers
        </p>
        {spec && (
          <p>
            Requirements version {spec.version} · {spec.status}
          </p>
        )}
        {spec?.status === 'Superseded' && (
          <details>
            <summary>Read the old requirements</summary>
            <p>These no longer count.</p>
            <pre className="saved-text">{spec.content}</pre>
          </details>
        )}
        <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
          Refresh the conversation
        </button>
      </details>
    </section>
  );
}
