import { useEffect, useState } from 'react';
import type { ProductClient } from './client';
import { heldReadback, useProjectQuery, useProjectScope } from './scope';
import { useOwnerAction } from './ownerAction';
import {
  actionWords,
  approvedTests,
  busyWork,
  changeStep,
  conditions,
  draftOf,
  failureWords,
  problemWords,
  reasonWords,
  runWords,
  stepWords,
  webTestPage,
  type Draft,
  type TestRun,
  type WebTestPage,
} from './webTestsModel';

const readTests = async (c: ProductClient, p: string, s: AbortSignal) =>
  webTestPage(await c.advanced('V9WebTests', p, s));

/** Tests of a simple web page: the proposal, the owner's approval, one run in Docker and its result. */
export function WebTests({ onBusy }: { onBusy: (busy: boolean) => void }) {
  const query = useProjectQuery('web-tests', readTests);
  const { client, projectId } = useProjectScope();
  const { reload } = query;
  const action = useOwnerAction(onBusy, reload);
  const readback = (s: AbortSignal) => readTests(action.client, action.projectId, s);
  const [live, setLive] = useState<WebTestPage | null>(null);
  const saved = heldReadback(query).value;
  const working = busyWork(saved);

  // Progress is saved without a project event, so busy work is read again until it ends.
  useEffect(() => {
    if (!working) return;
    const abort = new AbortController();
    let timer = 0;
    const next = () => {
      timer = window.setTimeout(() => {
        void readTests(client, projectId, abort.signal)
          .then((page) => {
            if (abort.signal.aborted) return;
            setLive(page);
            if (busyWork(page) === working) next();
            else reload();
          })
          .catch(() => {
            if (!abort.signal.aborted) next();
          });
      }, 2000);
    };
    next();
    return () => {
      abort.abort();
      window.clearTimeout(timer);
    };
  }, [working, client, projectId, reload]);

  const page = working && busyWork(live) === working ? live : saved;
  if (!page)
    return (
      <p role={query.error ? 'alert' : 'status'}>{query.error ?? 'Reading the saved tests…'}</p>
    );
  const { version, list } = page;
  if (!version)
    return (
      <p role="status">Only a finished project of HTML, CSS and JavaScript can be tested here.</p>
    );

  const disabled =
    query.loading || !!query.error || action.busy || action.uncertain || working !== null;
  const propose = () =>
    void action.run(
      (s) =>
        action.client.advanced('V9ProposeWebTests', action.projectId, s, {
          body: { runId: version.runId, sourceSha256: version.sourceSha256 },
        }),
      readback,
    );
  const stop = () => {
    if (working)
      void action.run(
        (s) =>
          action.client.advanced('V9CancelWebTests', action.projectId, s, {
            path: { id: working },
          }),
        readback,
      );
  };
  const running = page.runs.find((r) => r.state === 'Running');
  const last = page.runs.find((r) => r.state !== 'Running');
  return (
    <div className="web-tests">
      <p className="muted">
        The app opens the page in a browser inside Docker, does the steps you approved and looks at
        what appears. The container has no network and cannot see your files. It is removed after
        every run.
      </p>
      {(query.error || action.error) && (
        <p role="alert" className="error">
          {query.error ||
            (/^[A-Z0-9_]+$/.test(action.error) ? reasonWords(action.error) : action.error)}
        </p>
      )}
      {action.uncertain && (
        <button disabled={action.localBusy} onClick={() => void action.reconcile(readback)}>
          Check what was saved
        </button>
      )}
      {working && (
        <section aria-label="Working now">
          <p role="status">{running ? runWords(running) : 'QA is writing the test list.'}</p>
          <button disabled={action.busy || action.uncertain} onClick={stop}>
            Stop
          </button>
        </section>
      )}
      {!working && (!list || list.status === 'Failed' || list.status === 'Interrupted') && (
        <section aria-label="Test list">
          <h3>{list ? 'There is no test list' : 'Get a test list'}</h3>
          {list && <p role="status">{reasonWords(list.errorCode)}</p>}
          <p>
            The QA model on this computer turns the approved requirements into steps. You decide
            which of them count. Nothing runs yet.
          </p>
          <button className="primary" disabled={disabled} onClick={propose}>
            Ask QA for a test list
          </button>
        </section>
      )}
      {list?.status === 'Proposed' && list.testsSha256 && (
        <Approval
          key={list.id}
          list={list}
          disabled={disabled}
          onApprove={(draft) =>
            void action.run(
              (s) =>
                action.client.advanced('V9ApproveWebTests', action.projectId, s, {
                  path: { listId: list.id },
                  body: { testsSha256: list.testsSha256!, tests: approvedTests(draft) },
                }),
              readback,
            )
          }
          onAgain={propose}
        />
      )}
      {list?.status === 'Approved' && (
        <>
          <details className="quality-fold">
            <summary>
              Your approved tests <small>{list.tests.length}</small>
            </summary>
            <ol>
              {list.tests.map((t) => (
                <li key={t.id}>
                  <strong>{t.title}</strong>
                  <p className="muted">{t.steps.map(stepWords).join(' → ')}</p>
                </li>
              ))}
            </ol>
            <button disabled={disabled} onClick={propose}>
              Ask QA for a new list
            </button>
          </details>
          {!working && (
            <Start
              page={page}
              disabled={disabled}
              onStart={() =>
                void action.run(
                  (s) =>
                    action.client.advanced('V9StartWebTestRun', action.projectId, s, {
                      body: {
                        listId: list.id,
                        testsSha256: list.testsSha256!,
                        runId: version.runId,
                        sourceSha256: version.sourceSha256,
                        reviewBindingSha256: version.reviewBindingSha256,
                        acceptContainerRun: true,
                      },
                    }),
                  readback,
                )
              }
            />
          )}
        </>
      )}
      {last && <Result run={last} current={last.sourceSha256 === version.sourceSha256} />}
    </div>
  );
}

function Approval({
  list,
  disabled,
  onApprove,
  onAgain,
}: {
  list: NonNullable<WebTestPage['list']>;
  disabled: boolean;
  onApprove: (draft: Draft[]) => void;
  onAgain: () => void;
}) {
  const [draft, setDraft] = useState(() => draftOf(list.tests));
  const set = (index: number, change: Partial<Draft>) =>
    setDraft((old) => old.map((d, i) => (i === index ? { ...d, ...change } : d)));
  const count = draft.filter((d) => d.included).length;
  return (
    <section aria-label="Test list">
      <h3>Are these the right tests?</h3>
      <p>
        Written by the local model {list.model}. It can be wrong, so check the expected amounts.
        Leave out or correct what is not right.
      </p>
      <ol className="web-test-list">
        {draft.map(({ included, test }, index) => (
          <li key={test.id} data-included={included}>
            <label>
              <input
                type="checkbox"
                checked={included}
                disabled={disabled}
                onChange={(e) => set(index, { included: e.target.checked })}
              />{' '}
              <strong>{test.title}</strong>
            </label>
            <p className="muted">For: {test.requirement}</p>
            <ol>
              {test.steps.map((s, i) => (
                <li key={i}>{stepWords(s)}</li>
              ))}
            </ol>
            <details>
              <summary>Correct this test</summary>
              {test.steps.map((s, i) => (
                <div className="web-test-step" key={i}>
                  <span>
                    {i + 1}. {actionWords[s.action]}
                  </span>
                  {s.target !== null && (
                    <input
                      aria-label={`Name in step ${i + 1} of ${test.title}`}
                      value={s.target}
                      maxLength={120}
                      disabled={disabled}
                      onChange={(e) =>
                        set(index, { test: changeStep(test, i, { target: e.target.value }) })
                      }
                    />
                  )}
                  {s.value !== null && (
                    <input
                      aria-label={`Text in step ${i + 1} of ${test.title}`}
                      value={s.value}
                      maxLength={200}
                      disabled={disabled}
                      onChange={(e) =>
                        set(index, { test: changeStep(test, i, { value: e.target.value }) })
                      }
                    />
                  )}
                </div>
              ))}
            </details>
          </li>
        ))}
      </ol>
      <div className="button-row">
        <button
          className="primary"
          disabled={disabled || count === 0}
          onClick={() => onApprove(draft)}
        >
          Approve {count === 1 ? '1 test' : count + ' tests'}
        </button>
        <button disabled={disabled} onClick={onAgain}>
          Ask QA for a new list
        </button>
      </div>
      <p className="muted">Approving the tests does not run anything.</p>
    </section>
  );
}

function Start({
  page,
  disabled,
  onStart,
}: {
  page: WebTestPage;
  disabled: boolean;
  onStart: () => void;
}) {
  const needed = conditions(page);
  const ready = needed.every((c) => c.done);
  return (
    <section aria-label="Run the tests">
      <h3>{ready ? 'Run the tests on this version?' : 'The tests cannot run yet'}</h3>
      <ul className="web-test-needs">
        {needed.map((c) => (
          <li key={c.name} data-done={c.done}>
            {c.done ? '✓ ' : '○ '}
            {c.name}
            {!c.done && <span className="muted">. {c.note}</span>}
          </li>
        ))}
      </ul>
      <p className="digest">Version {page.version?.sourceSha256}</p>
      <button className="primary" disabled={disabled || !ready} onClick={onStart}>
        Run this version once in Docker
      </button>
    </section>
  );
}

function Result({ run, current }: { run: TestRun; current: boolean }) {
  return (
    <section aria-label="Last result">
      <h3>Last result{current ? '' : ', for an older version'}</h3>
      <p role="status">{runWords(run)}</p>
      {run.problems.length > 0 && (
        <ul>
          {run.problems.map((p, i) => (
            <li key={i}>{problemWords(p)}</li>
          ))}
        </ul>
      )}
      {run.results.length > 0 && (
        <ul className="web-test-results">
          {run.results.map((r) => (
            <li key={r.id} data-passed={r.passed}>
              <strong>{r.passed ? 'Passed' : 'Failed'}</strong> {r.title}
              {!r.passed && (
                <p>
                  Step {r.step}
                  {r.failedStep && ': ' + stepWords(r.failedStep)}. {failureWords(r.reason)}
                  {r.seen && <span className="muted"> On the page: {r.seen}</span>}
                </p>
              )}
            </li>
          ))}
        </ul>
      )}
      <details>
        <summary>Identifiers for this run</summary>
        <p className="digest">
          Run {run.id} · Version {run.sourceSha256} · Container {run.containerId ?? 'none'} ·{' '}
          {run.containerRemoved ? 'removed' : 'removal not confirmed'}
        </p>
      </details>
    </section>
  );
}
