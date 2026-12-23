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
  const attempt = useRef<{ key: string; requestId: string } | null>(null);
  const found = githubAddress(address);
  const typed = typedCommit.trim();
  const commitSha = found?.commitSha ?? (/^[a-f0-9]{40}$/.test(typed) ? typed : null);
  const ready = found && commitSha ? { repositoryUrl: found.repositoryUrl, commitSha } : null;

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy || !ready) return;
    const key = ready.repositoryUrl + '@' + ready.commitSha;
    if (attempt.current?.key !== key) attempt.current = { key, requestId: requestId() };
    setBusy(true);
    onBusy(true);
    setError('');
    let opened: string | null = null;
    try {
      opened = (
        await client.openGitHub(
          { requestId: attempt.current.requestId, ...ready },
          new AbortController().signal,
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
        Paste the address of a commit in a public GitHub project. The app downloads that one commit
        and reads it. It does not build, run or change it.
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
          placeholder="https://github.com/owner/project/commit/…"
          required
        />
        {address.trim() && !found && (
          <p className="muted" role="status">
            This is not a GitHub project address. It starts with https://github.com/ and names an
            owner and a project.
          </p>
        )}
        {found && !found.commitSha && (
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
              {found.branch
                ? 'This address names a branch or a short commit, which can change its meaning. '
                : 'The app needs one exact version. '}
              On GitHub, open the list of commits, choose the newest one, and copy its address or
              its full number.
            </p>
          </>
        )}
        {ready && found && (
          <p role="status">
            This opens <strong>{found.name}</strong> at commit{' '}
            <code className="digest">{ready.commitSha}</code>
          </p>
        )}
        {error && (
          <p role="alert" className="error">
            {error}
          </p>
        )}
        <div className="button-row">
          <button className="primary" disabled={busy || !ready}>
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
