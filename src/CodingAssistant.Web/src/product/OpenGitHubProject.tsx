import { useRef, useState, type FormEvent } from 'react';
import { ProductClient, ProductError, requestId } from './client';
import { githubAddress, reasonWords } from './guideModel';

export function OpenGitHubProject({
  client,
  onOpened,
  onCancel,
  onBusy,
}: {
  client: ProductClient;
  onOpened: (projectId: string) => void;
  onCancel: () => void;
  onBusy: (busy: boolean) => void;
}) {
  const [address, setAddress] = useState('');
  const [typedCommit, setTypedCommit] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // The same commit keeps its request ID, so trying again can never make a second project.
  const attempt = useRef<{ key: string; requestId: string; commitSha: string } | null>(null);
  const found = githubAddress(address);
  const typed = typedCommit.trim();
  const commitSha = found?.commitSha ?? (/^[a-f0-9]{40}$/.test(typed) ? typed : null);
  // A project address alone means its newest version; a branch or short commit still needs an exact one.
  const newest = !!found && !commitSha && !found.branch;
  const ready = !!found && (!!commitSha || newest);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy || !found || !ready) return;
    const { repositoryUrl } = found;
    const key = repositoryUrl + '@' + (commitSha ?? 'newest');
    setBusy(true);
    onBusy(true);
    setError('');
    let opened: string | null = null;
    try {
      const { signal } = new AbortController();
      if (attempt.current?.key !== key)
        attempt.current = {
          key,
          requestId: requestId(),
          commitSha: commitSha ?? (await client.newestCommit(repositoryUrl, signal)).commitSha,
        };
      const exact = attempt.current;
      opened = (
        await client.openGitHub(
          { requestId: exact.requestId, repositoryUrl, commitSha: exact.commitSha },
          signal,
        )
      ).projectId;
    } catch (failure) {
      setError(
        failure instanceof ProductError && failure.code
          ? reasonWords(failure.code)
          : 'The app did not confirm that the project was opened. You can try again; it will not be opened twice.',
      );
    }
    setBusy(false);
    onBusy(false);
    if (opened) onOpened(opened);
  }

  return (
    <section className="panel create-panel" aria-labelledby="open-heading">
      <p className="eyebrow">Open a GitHub project</p>
      <h1 id="open-heading">Which project do you want to understand?</h1>
      <p>
        Paste the address of a public GitHub project. The app downloads one exact version and reads
        it. It does not build, run or change it.
      </p>
      <form onSubmit={(e) => void submit(e)}>
        <label htmlFor="github-address">Address on GitHub</label>
        <input
          id="github-address"
          value={address}
          maxLength={400}
          disabled={busy}
          autoComplete="off"
          spellCheck={false}
          onChange={(e) => setAddress(e.target.value)}
          placeholder="https://github.com/owner/project"
          required
        />
        {address.trim() && !found && (
          <p className="muted" role="status">
            This is not a GitHub project address. It starts with https://github.com/ and names an
            owner and a project.
          </p>
        )}
        {found?.branch && (
          <>
            <label htmlFor="github-commit">Commit</label>
            <input
              id="github-commit"
              value={typedCommit}
              maxLength={60}
              disabled={busy}
              autoComplete="off"
              spellCheck={false}
              onChange={(e) => setTypedCommit(e.target.value)}
              placeholder="40 letters and digits"
            />
            <p className="muted">
              This address names a branch or a short commit. Paste the project address alone for its
              newest version, or give the full number of one commit.
            </p>
          </>
        )}
        {found && ready && (
          <p role="status">
            This opens{' '}
            {commitSha ? (
              <>
                <strong>{found.name}</strong> at commit <code className="digest">{commitSha}</code>
              </>
            ) : (
              <>
                the newest version of <strong>{found.name}</strong>. The app saves and shows its
                exact commit.
              </>
            )}
          </p>
        )}
        {error && (
          <p role="alert" className="error">
            {error}
          </p>
        )}
        <div className="button-row">
          <button type="submit" className="primary" disabled={busy || !ready}>
            {busy ? 'Downloading and reading…' : 'Open project'}
          </button>
          <button type="button" disabled={busy} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </form>
    </section>
  );
}
