import { useState, type ReactNode } from 'react';
import { hostChoice } from './coordinationModel';
import type { Policy } from './engineeringModel';
import type { Plan } from './planningModel';
import type { Review, ReviewKind } from './qualityModel';
import type { Proposal } from './repairReadback';
import type { readAdvice } from './repairActions';
import {
  adviceTitle,
  choiceLabel,
  choices,
  draftStatus,
  findingKey,
  findingRows,
  firstSentence,
  flowSteps,
  planKind,
  questionOperations,
  type FlowStage,
  type Pick,
} from './reviewFlowModel';

export const reviewName = (kind: ReviewKind) => (kind === 'lead' ? 'Lead' : 'QA');
const count = (n: number, word: string) => n + ' ' + word + (n === 1 ? '' : 's');

export function FlowSteps({ stage, repaired }: { stage: FlowStage | null; repaired: boolean }) {
  return (
    <ol className="flow-steps" aria-label="Progress">
      {flowSteps(stage, repaired).map((s) => (
        <li key={s.name} data-state={s.state} aria-current={s.state === 'Now' ? 'step' : undefined}>
          <strong>{s.name}</strong> <span>{s.state}</span>
        </li>
      ))}
    </ol>
  );
}

export type Option = { label: string; note: string; run: () => void; disabled?: boolean };
/** Everything else the owner can do now, next to the one main button. */
export function Options({ options }: { options: readonly Option[] }) {
  if (!options.length) return null;
  return (
    <div className="flow-options">
      <h4>Or do this instead</h4>
      <ul>
        {options.map((o) => (
          <li key={o.label}>
            <button disabled={o.disabled} onClick={o.run}>
              {o.label}
            </button>
            <span className="muted">{o.note}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

export function DecidePanel({
  review,
  kind,
  plan,
  picks,
  onPick,
  onSave,
  disabled,
}: {
  review: Review;
  kind: ReviewKind;
  plan: Proposal | null;
  picks: Readonly<Record<string, Pick>>;
  onPick: (key: string, pick: Pick) => void;
  onSave: () => void;
  disabled: boolean;
}) {
  const rows = findingRows(review, plan),
    draft = draftStatus(rows, picks);
  return (
    <>
      <p className="flow-list-name">
        <strong>{reviewName(kind)} review</strong> · {count(rows.length, 'finding')}
      </p>
      {rows.map((f) => {
        const pick = picks[f.key];
        return (
          <article className="flow-finding" key={f.key} aria-label={f.title}>
            <h4>{firstSentence(f.title)}</h4>
            <p className="muted">
              {f.severity} · {f.where}
            </p>
            <details>
              <summary>What the reviewer saw and suggests</summary>
              {firstSentence(f.title) !== f.title && <p>{f.title}</p>}
              <pre className="saved-text">{f.evidence}</pre>
              <p>{f.recommendation}</p>
            </details>
            {f.decision ? (
              <p>
                <strong>Saved: {choiceLabel(f.decision.classification)}.</strong>{' '}
                {f.decision.rationale}
              </p>
            ) : (
              <>
                <div className="button-row" role="group" aria-label={'Decision for: ' + f.title}>
                  {choices.map((c) => (
                    <button
                      key={c.key}
                      aria-pressed={pick?.choice === c.key}
                      onClick={() => onPick(f.key, { choice: c.key, reason: c.reason })}
                    >
                      {c.label}
                    </button>
                  ))}
                </div>
                {pick && (
                  <label>
                    Your reason, saved with the decision
                    <textarea
                      rows={2}
                      maxLength={500}
                      value={pick.reason}
                      onChange={(e) => onPick(f.key, { ...pick, reason: e.target.value })}
                    />
                  </label>
                )}
              </>
            )}
          </article>
        );
      })}
      {rows.some((f) => !f.decision) && (
        <div className="button-row">
          <button className="primary" disabled={disabled || !draft.complete} onClick={onSave}>
            Save decisions
          </button>
          <span className="muted" role="status">
            {draft.problem ??
              (draft.complete
                ? `This saves your answers: ${choices
                    .map((c) => ({
                      label: c.label,
                      n: rows.filter((f) => !f.decision && picks[f.key]?.choice === c.key).length,
                    }))
                    .filter((c) => c.n)
                    .map((c) => c.n + ' × ' + c.label)
                    .join(', ')}. They can't be changed afterwards.`
                : `${draft.decided} of ${draft.total} decided. Saved decisions can't be changed.`)}
          </span>
        </div>
      )}
    </>
  );
}

export function RepairPanel({
  plan,
  alternate,
  onApprove,
  disabled,
}: {
  plan: Proposal;
  alternate: boolean;
  onApprove: (paths: string[]) => void;
  disabled: boolean;
}) {
  // One repair rewrites at most three files, so a longer list needs a choice.
  const [paths, setPaths] = useState(() => plan.candidatePaths.slice(0, 3));
  const fixes = plan.findings.filter(
    (f) =>
      paths.includes(f.path) &&
      plan.decisions.some(
        (d) => findingKey(d) === findingKey(f) && d.classification === 'ImplementationDefect',
      ),
  );
  return (
    <>
      <p>
        The Software Engineer will fix {count(fixes.length, 'finding')} from the{' '}
        {reviewName(planKind(plan))} review by rewriting only{' '}
        <strong>{paths.join(', ') || 'no file yet'}</strong>.
      </p>
      <ul>
        {fixes.map((f) => (
          <li key={findingKey(f)}>{firstSentence(f.requirement)}</li>
        ))}
      </ul>
      {plan.candidatePaths.length > 3 && (
        <fieldset>
          <legend>One repair can change up to three files. The rest can go in a next round.</legend>
          {plan.candidatePaths.map((path) => (
            <label className="choice-row" key={path}>
              <input
                type="checkbox"
                checked={paths.includes(path)}
                disabled={!paths.includes(path) && paths.length >= 3}
                onChange={(e) =>
                  setPaths((old) =>
                    e.target.checked ? [...old, path] : old.filter((x) => x !== path),
                  )
                }
              />
              {path}
            </label>
          ))}
        </fieldset>
      )}
      {alternate && (
        <p>The last round did not get further, so this repair uses a different approach.</p>
      )}
      <p className="muted">
        The version you have now is kept. No code is run. Your approval counts only for exactly this
        code and these decisions.
      </p>
      <button
        className="primary"
        disabled={disabled || !paths.length}
        onClick={() => onApprove(paths)}
      >
        Approve repair
      </button>
      <details>
        <summary>Show the exact fingerprints</summary>
        <p className="digest">Code: {plan.sourceSha256}</p>
        <p className="digest">List of findings: {plan.proposalSha256}</p>
        <p className="digest">
          Your decisions: {plan.triageSha256} · revision {plan.revision}
        </p>
      </details>
    </>
  );
}

type Advice = NonNullable<Awaited<ReturnType<typeof readAdvice>>>;
export function AdviceNote({
  advice,
  policy,
  onWithdraw,
  disabled,
}: {
  advice: Advice;
  policy: Policy | null;
  onWithdraw: () => void;
  disabled: boolean;
}) {
  const m = advice.message;
  let body: ReactNode;
  if (advice.running) body = <p>The Technical Lead is reading the reviews.</p>;
  else if (m)
    body = (
      <>
        <p>
          <strong>{adviceTitle(m.kind)}</strong>
        </p>
        <p className="saved-text">{m.summary}</p>
        {hostChoice(m) && <p className="muted">{hostChoice(m)}</p>}
        <p className="muted">This is advice. Only you decide what happens next.</p>
      </>
    );
  else
    body = (
      <p>
        The Technical Lead gave no usable answer
        {advice.errorCode ? ' (' + advice.errorCode + ')' : ''}. You can ask again, or decide
        yourself.
      </p>
    );
  return (
    <aside className="flow-advice" aria-label="Advice from the Technical Lead" role="status">
      {body}
      {!advice.running && policy?.status === 'Approved' && (
        <button disabled={disabled} onClick={onWithdraw}>
          Withdraw the Technical Lead's permission
        </button>
      )}
    </aside>
  );
}

export function AskPanel({
  allowed,
  replaces,
  plan,
  sourceSha256,
  onAsk,
  disabled,
}: {
  plan: Plan | null;
  sourceSha256: string;
  /** An approved permission already covers the question. */
  allowed: boolean;
  /** An approved permission exists, but it does not cover the question. */
  replaces: boolean;
  onAsk: () => void;
  disabled: boolean;
}) {
  return (
    <>
      {allowed ? (
        <p>You already allowed this. The Technical Lead reads both reviews and sends you advice.</p>
      ) : (
        <>
          <p>
            <strong>You allow the Technical Lead to</strong> read both reviews, send you advice and
            propose another review.
          </p>
          <p>
            <strong>This does not allow it to</strong> change your code or start a repair. You can
            withdraw the permission at any time.
          </p>
          {replaces && <p>This replaces the permission you gave the team earlier.</p>}
        </>
      )}
      <button className="primary" disabled={disabled} onClick={onAsk}>
        {allowed ? 'Ask' : 'Allow and ask'}
      </button>
      <details>
        <summary>Show exactly what this click approves</summary>
        <ol>
          {!allowed && (
            <li>
              A permission with only these operations: {questionOperations.join(', ')}. It counts
              only for the approved plan, revision {plan?.revision}.
              <p className="digest">Plan: {plan?.planSha256}</p>
            </li>
          )}
          <li>
            One session about exactly this code.
            <p className="digest">Code: {sourceSha256}</p>
          </li>
          <li>One question to the Technical Lead in that session.</li>
        </ol>
      </details>
    </>
  );
}
