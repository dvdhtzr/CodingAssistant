import { useCallback, useEffect, useState } from 'react';
import type { ProductClient } from './client';
import { heldReadback, useProjectQuery, useProjectScope } from './scope';
import { useOwnerAction } from './ownerAction';
import { reasonWords } from './guideModel';
import {
  notStartable,
  partWords,
  progressWords,
  repositoryRunPage,
  resultWords,
  runningRun,
  stepWords,
  type RepositoryRun,
  type RepositoryRunPage,
} from './repositoryRunsModel';

/** Building and testing one version of a GitHub project in Docker: the owner's approval, progress and the result. */
export function RepositoryRuns({
  importId,
  onBusy,
}: {
  importId: string;
  onBusy: (busy: boolean) => void;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      repositoryRunPage(
        await c.advanced('V9RepositoryRuns', p, s, { path: { importId } }),
        importId,
      ),
    [importId],
  );
  const query = useProjectQuery('repository-runs:' + importId, read);
  const { client, projectId } = useProjectScope();
  const { reload } = query;
  const action = useOwnerAction(onBusy, reload);
  const readback = (s: AbortSignal) => read(action.client, action.projectId, s);
  const [live, setLive] = useState<RepositoryRunPage | null>(null);
  const saved = heldReadback(query).value;
  const workingId = runningRun(saved)?.id ?? null;

  // Progress is saved without a project event, so a run is read again until it ends.
  useEffect(() => {
    if (!workingId) return;
    const abort = new AbortController();
    let timer = 0;
    const next = () => {
      timer = window.setTimeout(() => {
        void read(client, projectId, abort.signal)
          .then((page) => {
            if (abort.signal.aborted) return;
            setLive(page);
            if (runningRun(page)?.id === workingId) next();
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
  }, [workingId, client, projectId, read, reload]);

  const page = workingId && runningRun(live)?.id === workingId ? live : saved;
  if (!page)
    return (
      <p role={query.error ? 'alert' : 'status'}>{query.error ?? 'Reading the saved runs…'}</p>
    );
  const running = runningRun(page);
  const last = page.runs.find((r) => r.state !== 'Running');
  const disabled = query.loading || !!query.error || action.busy || action.uncertain;
  const start = () => {
    if (page.sourceSha256)
      void action.run(
        (s) =>
          action.client.advanced('V9StartRepositoryRun', action.projectId, s, {
            path: { importId },
            body: {
              sourceRevision: page.sourceRevision,
              sourceSha256: page.sourceSha256!,
              acceptContainerRun: true,
            },
          }),
        readback,
      );
  };
  const stop = (runId: string) =>
    void action.run(
      (s) =>
        action.client.advanced('V9CancelRepositoryRun', action.projectId, s, {
          path: { importId, runId },
        }),
      readback,
    );
  return (
    <section className="next-step" aria-label="Build and test">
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
      {running ? (
        <>
          <h2>Building and testing in Docker</h2>
          <p role="status">{progressWords(running)} You can leave this page.</p>
          <button disabled={disabled} onClick={() => stop(running.id)}>
            Stop
          </button>
        </>
      ) : (
        <>
          {last && <Result run={last} />}
          <Start page={page} again={!!last} disabled={disabled} onStart={start} />
        </>
      )}
    </section>
  );
}

function Start({
  page,
  again,
  disabled,
  onStart,
}: {
  page: RepositoryRunPage;
  again: boolean;
  disabled: boolean;
  onStart: () => void;
}) {
  const reason = notStartable(page);
  if (reason)
    return (
      <>
        {!again && <h2>Build and test in Docker</h2>}
        <p>{reason}</p>
      </>
    );
  const what = (
    <>
      <ul>
        {page.parts.map((p, i) => (
          <li key={i}>{partWords(p)}</li>
        ))}
      </ul>
      <p>
        This runs the project’s own code, in new containers only. They cannot see your files.
        Packages come from nuget.org and npmjs.com. After that, the project has no network.
        {page.parts.some((p) => p.start) &&
          ' Then it starts, and a browser in a container takes a picture of each page.'}{' '}
        Everything is removed afterwards.
      </p>
      <p className="digest">Version {page.sourceSha256}</p>
    </>
  );
  return again ? (
    <>
      <button disabled={disabled} onClick={onStart}>
        Build and test again
      </button>
      <details className="quality-fold">
        <summary>What a run does</summary>
        {what}
      </details>
    </>
  ) : (
    <>
      <h2>Build and test this version?</h2>
      {what}
      <button className="primary" disabled={disabled} onClick={onStart}>
        Build and test once in Docker
      </button>
    </>
  );
}

function Result({ run }: { run: RepositoryRun }) {
  const words = resultWords(run);
  return (
    <>
      <h2>{words.title}</h2>
      <p role="status">{words.text}</p>
      {run.steps.map(
        (s, i) =>
          s.page && (
            <figure key={i} className="run-page">
              {s.page.jpeg && (
                <img
                  src={'data:image/jpeg;base64,' + s.page.jpeg}
                  alt={'First page of ' + s.part}
                />
              )}
              <figcaption>
                {s.part} answered with {s.page.status}
                {s.page.title && <>: “{s.page.title}”</>}
              </figcaption>
            </figure>
          ),
      )}
      {run.steps.length > 0 && (
        <ul className="run-steps">
          {run.steps.map((s, i) => (
            <li key={i} data-status={s.status}>
              {s.output ? (
                <details open={s.status === 'Failed' || s.status === 'TimedOut'}>
                  <summary>{stepWords(s)}</summary>
                  {s.failedTests.length > 0 && (
                    <ul>
                      {s.failedTests.map((t) => (
                        <li key={t}>{t}</li>
                      ))}
                    </ul>
                  )}
                  <pre className="source-code">{s.output}</pre>
                </details>
              ) : (
                stepWords(s)
              )}
            </li>
          ))}
        </ul>
      )}
      <p className="muted">
        {run.outcome !== 'Blocked' &&
          run.state === 'Recorded' &&
          'The numbers are what the project’s own programs reported. '}
        Run on {new Date(run.startedUtc).toLocaleString('en-US')}.{' '}
        {run.containersRemoved
          ? 'Its containers are gone.'
          : 'It is not confirmed that its containers are gone.'}
      </p>
    </>
  );
}
