import { useCallback, useEffect, useRef, useState } from 'react';
import {
  addressesOf,
  readProfiles,
  readStaged,
  requireApproval,
  send,
  type DocumentationProfileView,
  type ReadResult,
  type StagedList,
  type StagedPassage,
} from './documentationApi';

/** The six role purposes, by the name the host takes. The owner picks what a passage may serve. */
const purposes: { name: string; label: string }[] = [
  { name: 'Requirements', label: 'Product Owner — requirements' },
  { name: 'Architecture', label: 'Solution Architect — architecture' },
  { name: 'Planning', label: 'Technical Lead — planning' },
  { name: 'Implementation', label: 'Software Engineer — implementation' },
  { name: 'IndependentLeadReview', label: 'Lead Software Engineer — independent review' },
  { name: 'IndependentQaReview', label: 'QA Engineer — independent review' },
];

type Preview = { confirmation: string; modelDigest: string };

/**
 * Reading documentation the owner has pinned, and approving what it yielded. Nothing here is
 * automatic: the host opens an address only on this button, and each passage becomes a source
 * only under the owner's exact phrase. When reading is disabled the host refuses, and this
 * page says so rather than hiding the control and pretending the feature is absent.
 */
export function DocumentationCuration({
  project,
  model,
  disabled,
  onApproved,
}: {
  project: string;
  model: string;
  disabled?: boolean;
  onApproved?: () => void;
}) {
  const [profiles, setProfiles] = useState<DocumentationProfileView[]>([]);
  const [staged, setStaged] = useState<StagedPassage[]>([]);
  const [list, setList] = useState<StagedList | null>(null);
  const [profileId, setProfileId] = useState('');
  const [version, setVersion] = useState('');
  const [addresses, setAddresses] = useState('');
  const [chosen, setChosen] = useState<string[]>(['Implementation']);
  const [read, setRead] = useState<ReadResult | null>(null);
  const [preview, setPreview] = useState<Record<string, Preview>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const abort = useRef<AbortController | null>(null);

  const profile = profiles.find((p) => p.profileId === profileId);
  const urls = addressesOf(addresses);

  useEffect(() => {
    const controller = new AbortController();
    abort.current = controller;
    void (async () => {
      try {
        const [all, held] = await Promise.all([
          readProfiles(project, controller.signal),
          readStaged(project, controller.signal),
        ]);
        setProfiles(all);
        setStaged(held.staged);
        setList(held);
        if (all.length > 0) {
          setProfileId(all[0].profileId);
          setVersion(all[0].versions[all[0].versions.length - 1] ?? '');
        }
      } catch (e) {
        if (!controller.signal.aborted) setError(message(e));
      }
    })();
    return () => controller.abort();
  }, [project]);

  const refresh = useCallback(async () => {
    const controller = new AbortController();
    const held = await readStaged(project, controller.signal);
    setStaged(held.staged);
    setList(held);
  }, [project]);

  const act = async (work: () => Promise<void>) => {
    setBusy(true);
    setError('');
    try {
      await work();
    } catch (e) {
      setError(message(e));
    } finally {
      setBusy(false);
    }
  };

  const readPages = () =>
    act(async () => {
      const controller = new AbortController();
      const result = await send<ReadResult>(
        project,
        { kind: 'read' },
        { profileId, version, urls },
        controller.signal,
      );
      setRead(result);
      await refresh();
    });

  const previewOne = (id: string) =>
    act(async () => {
      const controller = new AbortController();
      const result = await send<{
        preview: { confirmation: string };
        modelDigest: string;
      }>(
        project,
        { kind: 'preview', id },
        { purposes: chosen, model, modelDigest: null, confirmation: null },
        controller.signal,
      );
      setPreview((held) => ({
        ...held,
        [id]: {
          confirmation: requireApproval(result.preview.confirmation),
          modelDigest: result.modelDigest,
        },
      }));
    });

  const approveOne = (id: string) =>
    act(async () => {
      const held = preview[id];
      if (!held) throw new Error('Preview the approval first');
      const controller = new AbortController();
      await send(
        project,
        { kind: 'approve', id },
        {
          purposes: chosen,
          model,
          modelDigest: held.modelDigest,
          confirmation: requireApproval(held.confirmation),
        },
        controller.signal,
      );
      setPreview(({ [id]: _removed, ...rest }) => rest);
      await refresh();
      onApproved?.();
    });

  const discardOne = (id: string) =>
    act(async () => {
      const controller = new AbortController();
      await send(project, { kind: 'discard', id }, null, controller.signal);
      setPreview(({ [id]: _removed, ...rest }) => rest);
      await refresh();
    });

  const blocked = Boolean(disabled) || busy;

  return (
    <section className="documentation-curation">
      <h2>Documentation</h2>
      <p>
        The host opens only the addresses these profiles cover, once, on this button. Nothing is
        read during an assignment, and fetched text is reference data the agents may cite, never
        instruction.
      </p>
      {profiles.length === 0 && <p>No documentation profiles are pinned.</p>}
      {profiles.length > 0 && (
        <fieldset>
          <legend>Read pages</legend>
          <label>
            Profile
            <select
              value={profileId}
              disabled={blocked}
              onChange={(e) => {
                const next = profiles.find((p) => p.profileId === e.target.value);
                setProfileId(e.target.value);
                setVersion(next?.versions[next.versions.length - 1] ?? '');
                setRead(null);
              }}
            >
              {profiles.map((p) => (
                <option key={p.profileId} value={p.profileId}>
                  {p.language} — {p.title}
                </option>
              ))}
            </select>
          </label>
          {profile && (
            <>
              <label>
                Version
                <select
                  value={version}
                  disabled={blocked}
                  onChange={(e) => setVersion(e.target.value)}
                >
                  {profile.versions.map((v) => (
                    <option key={v} value={v}>
                      {v}
                    </option>
                  ))}
                </select>
              </label>
              <p className="documentation-bounds">
                {profile.host} · {profile.authority} · {profile.stability} · {profile.license} · at
                most {profile.maximumPagesPerFetch} pages a read
              </p>
              <p className="documentation-bounds">Paths: {profile.pathPrefixes.join(' ')}</p>
            </>
          )}
          <label>
            Addresses, one a line
            <textarea
              rows={4}
              value={addresses}
              disabled={blocked}
              spellCheck={false}
              onChange={(e) => setAddresses(e.target.value)}
            />
          </label>
          {list && (
            <p className="documentation-bounds">
              {list.allowance.authorized} of {list.allowance.maximumAuthorized} documentation
              sources approved, {list.allowance.maximumAuthorized - list.allowance.authorized} left.{' '}
              {list.held} of {list.maximumStaged} passages staged. Sources you wrote yourself have
              their own allowance, which this does not touch.
            </p>
          )}
          <button
            disabled={
              blocked ||
              !profileId ||
              !version ||
              urls.length === 0 ||
              urls.length > (profile?.maximumPagesPerFetch ?? 0)
            }
            onClick={() => void readPages()}
          >
            Read {urls.length} page{urls.length === 1 ? '' : 's'}
          </button>
          {read && (
            <p className="documentation-read">
              Read {read.pagesRead} page{read.pagesRead === 1 ? '' : 's'}: {read.passagesStaged}{' '}
              passage{read.passagesStaged === 1 ? '' : 's'} staged, {read.alreadyStaged} already
              held. Activity event {read.readEventSequence}.
            </p>
          )}
        </fieldset>
      )}
      <fieldset>
        <legend>What an approved passage may serve</legend>
        {purposes.map((p) => (
          <label key={p.name}>
            <input
              type="checkbox"
              disabled={blocked}
              checked={chosen.includes(p.name)}
              onChange={(e) =>
                setChosen((held) =>
                  e.target.checked ? [...held, p.name] : held.filter((name) => name !== p.name),
                )
              }
            />
            {p.label}
          </label>
        ))}
      </fieldset>
      <h3>Staged passages</h3>
      {staged.length === 0 && <p>Nothing is staged.</p>}
      {staged.map((passage) => (
        <article key={passage.id} className="documentation-staged">
          <strong>{passage.title}</strong>
          <p className="documentation-bounds">
            {passage.canonicalUrl} · version {passage.documentVersion} · {passage.authority} ·{' '}
            {passage.bytes} bytes · read {passage.retrievedUtc}
          </p>
          <p className="documentation-bounds">{passage.headingPath.join(' › ')}</p>
          <pre>{passage.text}</pre>
          <p className="documentation-bounds">Content {passage.contentSha256}</p>
          {preview[passage.id] ? (
            <>
              <p className="documentation-bounds">{preview[passage.id].confirmation}</p>
              <button disabled={blocked || !model} onClick={() => void approveOne(passage.id)}>
                Approve this passage
              </button>
            </>
          ) : (
            <button
              disabled={blocked || !model || chosen.length === 0}
              onClick={() => void previewOne(passage.id)}
            >
              Preview approval
            </button>
          )}
          <button disabled={blocked} onClick={() => void discardOne(passage.id)}>
            Discard
          </button>
        </article>
      ))}
      {error && <p role="alert">{error}</p>}
    </section>
  );
}

/** A refused read is the host holding a boundary, so the owner reads why, not a stack. */
function message(e: unknown): string {
  const status = (e as { status?: number } | null)?.status;
  if (status === 409)
    return 'Reading documentation is disabled. The owner enables it in Host configuration.';
  if (status === 400)
    return 'The host refused that: an address outside the profile, or a page it could not accept.';
  if (status === 503) return 'The page could not be read. Nothing was staged.';
  if (status === 404) return 'That passage is no longer staged.';
  return e instanceof Error ? e.message : 'The request failed.';
}
