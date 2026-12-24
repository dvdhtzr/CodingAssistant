import { useCallback, useEffect, useState } from 'react';
import type { ProductClient } from './client';
import { heldReadback, useProjectDisplay, useProjectQuery, useProjectScope } from './scope';
import { useOwnerAction } from './ownerAction';
import { text } from './planningModel';
import { importedPath, type ImportedRepository } from './importModel';
import { LeftOut, readImports } from './PublicAtlasImports';
import { RepositoryRuns } from './RepositoryRuns';
import { ProjectChanges } from './ProjectChanges';
import {
  guidePage,
  guideSteps,
  outlookWords,
  placeWords,
  reasonWords,
  roleWords,
  writing,
  type FactList,
  type GuidePage,
  type GuideSection,
  type RunNote,
  type RunPlan,
} from './guideModel';

const never = async () => [];
export function useImports() {
  const { projectId } = useProjectScope();
  return useProjectDisplay('atlas-imports', projectId ? readImports : never, !!projectId);
}

export function CodeGuide({ onBusy }: { onBusy: (busy: boolean) => void }) {
  const imports = useImports();
  const [chosen, setChosen] = useState('');
  const newest = [...(imports.value ?? [])].sort((a, b) =>
    b.createdUtc.localeCompare(a.createdUtc),
  );
  const selected = newest.find((i) => i.id === chosen) ?? newest[0];
  if (!selected)
    return (
      <p role={imports.error ? 'alert' : 'status'}>
        {imports.error ??
          (imports.loading
            ? 'Reading the saved code…'
            : 'This project has no code from GitHub. Use “Open a GitHub project” at the top.')}
      </p>
    );
  return (
    <div className="code-guide">
      {newest.length > 1 && (
        <label>
          Saved commit
          <select value={selected.id} onChange={(e) => setChosen(e.target.value)}>
            {newest.map((i) => (
              <option key={i.id} value={i.id}>
                {i.repositoryUrl.slice('https://github.com/'.length)} at {i.commitSha.slice(0, 12)}
              </option>
            ))}
          </select>
        </label>
      )}
      <Guide key={selected.id} selected={selected} onBusy={onBusy} />
    </div>
  );
}

function Guide({
  selected,
  onBusy,
}: {
  selected: ImportedRepository;
  onBusy: (busy: boolean) => void;
}) {
  const importId = selected.id;
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      guidePage(await c.advanced('V9ProjectGuide', p, s, { path: { importId } }), p, importId),
    [importId],
  );
  const query = useProjectQuery('guide:' + importId, read);
  const { client, projectId, reload } = { ...useProjectScope(), reload: query.reload };
  const action = useOwnerAction(onBusy, query.reload);
  const readback = (s: AbortSignal) => read(action.client, action.projectId, s);
  const [live, setLive] = useState<GuidePage | null>(null);
  const [downloadError, setDownloadError] = useState('');
  const saved = heldReadback(query).value;
  const runningId = saved?.guide?.status === 'Running' ? saved.guide.id : null;

  // Parts are saved one by one, and saving a part sends no project event, so a running guide is read again.
  useEffect(() => {
    if (!runningId) return;
    const abort = new AbortController();
    let timer = 0;
    const next = () => {
      timer = window.setTimeout(() => {
        void read(client, projectId, abort.signal)
          .then((page) => {
            if (abort.signal.aborted) return;
            setLive(page);
            if (page.guide?.status === 'Running') next();
            else reload();
          })
          .catch(() => {
            if (!abort.signal.aborted) next();
          });
      }, 3000);
    };
    next();
    return () => {
      abort.abort();
      window.clearTimeout(timer);
    };
  }, [runningId, client, projectId, read, reload]);

  const page = runningId && live?.guide?.id === runningId ? live : saved;
  if (!page)
    return (
      <p role={query.error ? 'alert' : 'status'}>{query.error ?? 'Reading the saved code…'}</p>
    );
  const guide = page.guide;
  const disabled = query.loading || !!query.error || action.busy || action.uncertain;
  const start = () =>
    void action.run(
      (s) =>
        action.client.advanced('V9StartProjectGuide', action.projectId, s, {
          path: { importId },
          body: { sourceRevision: page.import.sourceRevision },
        }),
      readback,
    );
  const stop = (guideId: string) =>
    void action.run(
      (s) =>
        action.client.advanced('V9CancelProjectGuide', action.projectId, s, {
          path: { importId, guideId },
        }),
      readback,
    );
  async function download(guideId: string) {
    setDownloadError('');
    try {
      const blob = await client.guideMarkdown(
        projectId,
        importId,
        guideId,
        new AbortController().signal,
      );
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download =
        page!.import.repositoryUrl.split('/').at(-1) +
        '-' +
        page!.import.commitSha.slice(0, 12) +
        '-guide.md';
      a.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch {
      setDownloadError('The guide could not be downloaded. Try again.');
    }
  }
  return (
    <>
      <p className="guide-commit">
        <strong>{page.import.repositoryUrl.slice('https://github.com/'.length)}</strong> at commit{' '}
        <code className="digest">{page.import.commitSha}</code>
        <br />
        <span className="muted">Opening it only reads it. Nothing runs until you start it.</span>
      </p>
      <ol className="flow-steps guide-steps" aria-label="Progress">
        {guideSteps(guide).map((s) => (
          <li
            key={s.name}
            data-state={s.state}
            aria-current={s.state === 'Now' ? 'step' : undefined}
          >
            <strong>{s.name}</strong> <span>{s.state}</span>
          </li>
        ))}
      </ol>
      {(query.error || action.error || downloadError) && (
        <p role="alert" className="error">
          {query.error ||
            downloadError ||
            (/^[A-Z0-9_]+$/.test(action.error) ? reasonWords(action.error) : action.error)}
        </p>
      )}
      {action.uncertain && (
        <button disabled={action.localBusy} onClick={() => void action.reconcile(readback)}>
          Check what was saved
        </button>
      )}
      <NextStep
        guide={guide}
        nothingRead={page.facts.files === 0}
        disabled={disabled}
        onStart={start}
        onStop={stop}
        onDownload={(id) => void download(id)}
      />
      <RepositoryRuns importId={importId} onBusy={onBusy} />
      {page.facts.files > 0 && (
        <ProjectChanges
          importId={importId}
          sourceRevision={page.import.sourceRevision}
          fileName={
            page.import.repositoryUrl.split('/').at(-1) + '-' + page.import.commitSha.slice(0, 12)
          }
          onBusy={onBusy}
        />
      )}
      {guide && guide.sections.length > 0 && (
        <section className="guide-text" aria-label="Guide">
          {guide.sections.map((s) => (
            <Part key={s.kind} section={s} importId={importId} />
          ))}
          <p className="muted">
            Written by the local model {guide.model}. The app checked that every file and line named
            here exists in this commit. It did not check that the sentences are right.
          </p>
        </section>
      )}
      <HowItRuns run={page.run} importId={importId} />
      <Facts page={page} importId={importId} />
    </>
  );
}

function NextStep({
  guide,
  nothingRead,
  disabled,
  onStart,
  onStop,
  onDownload,
}: {
  guide: GuidePage['guide'];
  nothingRead: boolean;
  disabled: boolean;
  onStart: () => void;
  onStop: (id: string) => void;
  onDownload: (id: string) => void;
}) {
  if (nothingRead)
    return (
      <section className="next-step" aria-label="Next step">
        <h2>There is nothing to explain</h2>
        <p>The app could not read any file in this commit. The reasons are listed below.</p>
      </section>
    );
  if (guide?.status === 'Running')
    return (
      <section className="next-step" aria-label="Next step">
        <h2>The guide is being written</h2>
        <p role="status">
          {writing(guide.sections.length)}. Finished parts appear below. You can leave this page.
        </p>
        <button disabled={disabled} onClick={() => onStop(guide.id)}>
          Stop
        </button>
      </section>
    );
  if (guide?.status === 'Completed')
    return (
      <section className="next-step" aria-label="Next step">
        <h2>Your guide is ready</h2>
        <p>Read it below. Open a file name to see the lines a sentence is about.</p>
        <div className="button-row">
          <button className="primary" onClick={() => onDownload(guide.id)}>
            Download as Markdown
          </button>
          <button disabled={disabled} onClick={onStart}>
            Write it again
          </button>
        </div>
        <p className="muted">
          A new guide takes the place of this one. Download this one first if you want to keep it.
        </p>
      </section>
    );
  return (
    <section className="next-step" aria-label="Next step">
      <h2>{guide ? 'The guide was not finished' : 'Get a guide to this code'}</h2>
      {guide && <p role="status">{reasonWords(guide.errorCode)}</p>}
      <p>
        A model on this computer reads parts of the code and writes what it does, how it is built
        up, where to change what and open questions. Every sentence names a file and lines.
      </p>
      <button className="primary" disabled={disabled} onClick={onStart}>
        {guide ? 'Write the guide again' : 'Write the guide'}
      </button>
    </section>
  );
}

function Part({ section, importId }: { section: GuideSection; importId: string }) {
  return (
    <article>
      <h3>{section.heading}</h3>
      {section.statements.length === 0 && (
        <p className="muted">
          {section.answered
            ? 'Nothing was found that the app could check.'
            : 'The model gave no usable answer for this part.'}
        </p>
      )}
      <ul>
        {section.statements.map((s, i) => (
          <li key={i}>
            {s.text}
            <Place importId={importId} path={s.path} start={s.startLine} end={s.endLine} />
          </li>
        ))}
      </ul>
      {section.leftOut > 0 && (
        <p className="muted">
          {section.leftOut === 1 ? '1 sentence was' : section.leftOut + ' sentences were'} left out,
          because the file or lines did not check out.
        </p>
      )}
    </article>
  );
}

function Place({
  importId,
  path,
  start,
  end,
}: {
  importId: string;
  path: string;
  start: number;
  end: number;
}) {
  const [open, setOpen] = useState(false);
  return (
    <details className="guide-place" onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary>{placeWords(path, start, end)}</summary>
      {open && <SavedLines importId={importId} path={path} start={start} end={end} />}
    </details>
  );
}

function SavedLines({
  importId,
  path,
  start,
  end,
}: {
  importId: string;
  path: string;
  start: number;
  end: number;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const r = await c.advanced('V9AtlasImportFile', p, s, {
        path: { importId },
        query: { path },
      });
      if (importedPath(r.path) !== path) throw Error('Wrong imported file');
      return text(r.content, 2_000_000).split('\n');
    },
    [importId, path],
  );
  const q = useProjectDisplay('import-lines:' + importId + ':' + path, read);
  if (!q.value) return <p role={q.error ? 'alert' : 'status'}>{q.error ?? 'Reading the file…'}</p>;
  return (
    <pre className="source-code">
      <code>
        {q.value
          .slice(start - 1, end)
          .map((line, i) => String(start + i).padStart(5) + '  ' + line.replace(/\r$/, ''))
          .join('\n')}
      </code>
    </pre>
  );
}

function HowItRuns({ run, importId }: { run: RunPlan; importId: string }) {
  return (
    <section className="guide-facts" aria-label="How it would run">
      <h2>How it would run</h2>
      <p>{outlookWords[run.outlook]}</p>
      <p className="muted">
        Read from the saved files, without a model. Only a real run can confirm it.
      </p>
      <ul className="run-parts">
        {run.parts.map((p) => (
          <li key={p.path}>
            <strong>{p.name}</strong>{' '}
            <span className="muted">
              {roleWords[p.role]} · {p.tool}
              {p.packages > 0 &&
                ` · ${p.packages} package${p.packages === 1 ? '' : 's'} to download`}
              {p.port && ` · port ${p.port}`}
            </span>
            {(p.build || p.test || p.start) && (
              <dl className="run-commands">
                {(
                  [
                    ['Build', p.build],
                    ['Test', p.test],
                    ['Start', p.start],
                  ] as const
                ).map(
                  ([name, value]) =>
                    value && (
                      <div key={name}>
                        <dt>{name}</dt>
                        <dd>
                          <code>{value}</code>
                        </dd>
                      </div>
                    ),
                )}
              </dl>
            )}
            <Notes notes={p.notes} importId={importId} />
            <Place importId={importId} path={p.path} start={p.line} end={p.line} />
          </li>
        ))}
      </ul>
      {run.totalParts > run.parts.length && (
        <p className="muted">
          Showing {run.parts.length} of {run.totalParts} parts.
        </p>
      )}
      <Notes notes={run.notes} importId={importId} places />
    </section>
  );
}

function Notes({
  notes,
  importId,
  places = false,
}: {
  notes: readonly RunNote[];
  importId: string;
  places?: boolean;
}) {
  return notes.map((n) => (
    <div className="run-note" key={n.text}>
      <p>
        <strong>{n.stops ? 'Stops it: ' : 'Good to know: '}</strong>
        {n.text}
      </p>
      {places && <Place importId={importId} path={n.path} start={n.line} end={n.line} />}
    </div>
  ));
}

function Facts({ page, importId }: { page: GuidePage; importId: string }) {
  const f = page.facts;
  const lists: [string, FactList][] = [
    ['Projects', f.projects],
    ['Where it starts', f.entryPoints],
    ['Dependencies', f.dependencies],
    ['Tests', f.tests],
    ['Automatic workflows', f.automation],
    ['Documents', f.documents],
  ];
  return (
    <section className="guide-facts" aria-label="Facts">
      <h2>Facts</h2>
      <p className="muted">Read by the app from the saved files, without a model.</p>
      <p>
        {f.files} files, {f.lines.toLocaleString('en-US')} lines.{' '}
        {f.languages
          .slice(0, 6)
          .map((l) => l.name + ' ' + l.lines.toLocaleString('en-US'))
          .join(' · ')}
      </p>
      {lists.map(([name, list]) => (
        <details className="quality-fold" key={name}>
          <summary>
            {name} <small>{list.total === 0 ? 'None found' : list.total}</small>
          </summary>
          <ul>
            {list.items.map((x, i) => (
              <li key={i}>
                <strong>{x.name}</strong> <span className="muted">{x.detail}</span>
                <Place importId={importId} path={x.path} start={x.line} end={x.line} />
              </li>
            ))}
          </ul>
          {list.total > list.items.length && (
            <p className="muted">
              Showing {list.items.length} of {list.total}.
            </p>
          )}
        </details>
      ))}
      <LeftOut diagnostics={page.leftOut} />
    </section>
  );
}
