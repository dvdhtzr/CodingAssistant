import { useEffect, useRef, useState } from 'react';
import { ApiError, getJson as standaloneRead, projectPath, sessionToken } from '../shared/api';
import type { WorkspaceBoundary } from '../shared/workspaceBoundary';

type Project = { id: string; title: string };
type Grant = {
  grantId: string;
  endpoint: string;
  role: string;
  purpose: string;
  model: string;
  modelDigest: string;
  approvalSha256: string;
  schemaSha256: string;
  tool: string;
  state: string;
  revokedUtc: string | null;
  invocationId: string | null;
  invocationSha256: string | null;
  selectionLeaseId: string | null;
  selectionSha256: string | null;
  argumentSha256: string | null;
  resultSha256: string | null;
  continuationLeaseId: string | null;
  continuationSha256: string | null;
};
type Preview = {
  confirmation: string;
  endpoint?: string;
  role?: string;
  purpose?: string;
  model?: string;
  modelDigest?: string;
  schemaSha256?: string;
  tool?: string;
  question?: string;
  invocationSha256?: string;
};
type Result = {
  fact: string;
  resultSha256: string;
  selectionLeaseId: string;
  continuationLeaseId: string;
  executionEnabled: boolean;
};
type Operation = 'grants/approve' | 'grants/revoke' | 'invocations/run';
type Path = Operation | 'grants/preview' | 'grants/revoke-preview' | 'invocations/preview';
type Prepared = {
  operation: Operation;
  body: Record<string, string>;
  phrase: string;
  details: string;
};

const newId = () => crypto.randomUUID().replaceAll('-', '');
const paths: readonly Path[] = [
  'grants/approve',
  'grants/revoke',
  'invocations/run',
  'grants/preview',
  'grants/revoke-preview',
  'invocations/preview',
];
const prefixes: Record<Operation, string> = {
  'grants/approve': 'APPROVE MCP FIXTURE ',
  'grants/revoke': 'REVOKE MCP FIXTURE ',
  'invocations/run': 'AUTHORIZE MCP FIXTURE INVOCATION ',
};

async function standaloneWrite<T>(
  project: string,
  path: Path,
  body: object,
  signal: AbortSignal,
): Promise<T> {
  if (!paths.includes(path)) throw new Error('Invalid MCP operation');
  const token = await sessionToken();
  if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
  const response = await fetch(projectPath(project) + '/mcp-fixture/' + path, {
    method: 'POST',
    cache: 'no-store',
    credentials: 'omit',
    signal,
    headers: {
      Authorization: 'Bearer ' + token,
      'Content-Type': 'application/json',
      'X-CodingAssistant-Client': 'mcp-workspace',
    },
    body: JSON.stringify(body),
  });
  if (!response.ok) throw new ApiError(response.status);
  return (response.status === 204 ? undefined : await response.json()) as T;
}

export function Capabilities() {
  const [projects, setProjects] = useState<Project[]>([]);
  const [project, setProject] = useState('');
  const [error, setError] = useState(false);
  useEffect(() => {
    const c = new AbortController();
    standaloneRead<Project[]>('/api/projects?limit=100', c.signal)
      .then((items) => {
        if (!c.signal.aborted) {
          const requested = new URLSearchParams(window.location.search).get('project');
          setProjects(items);
          setProject(
            requested === null
              ? (items[0]?.id ?? '')
              : (items.find((p) => p.id === requested)?.id ?? ''),
          );
        }
      })
      .catch(() => {
        if (!c.signal.aborted) setError(true);
      });
    return () => c.abort();
  }, []);
  return (
    <main className="workspace">
      <header className="topbar">
        <a className="brand" href="/observatory">
          Agent Observatory
        </a>
        <h1>Agent Capabilities (MCP)</h1>
        <label>
          Project{' '}
          <select value={project} onChange={(e) => setProject(e.target.value)}>
            <option value="">Select project</option>
            {projects.map((p) => (
              <option key={p.id} value={p.id}>
                {p.title}
              </option>
            ))}
          </select>
        </label>
      </header>
      {error && <p role="alert">Project readback unavailable.</p>}
      {project && <ProjectCapabilities key={project} project={project} />}
    </main>
  );
}

export function ProjectCapabilities({
  project,
  transport,
  claim,
  claimOperation,
  mutationBlocked,
  onBusy,
  onChanged,
  onGrants,
}: {
  project: string;
  /** Told the saved grants as they are read, so a surrounding shell can draw them. The
   * standalone page passes no handler. */
  onGrants?: (grants: readonly Grant[], readable: boolean) => void;
} & WorkspaceBoundary) {
  const getJson = transport?.read ?? standaloneRead;
  const post = transport?.write ?? standaloneWrite;
  const release = useRef<((uncertain: boolean) => void) | null>(null);
  const outcome = useRef<((signal: AbortSignal) => Promise<unknown>) | null>(null);
  const [grants, setGrants] = useState<Grant[]>([]);
  const report = useRef(onGrants);
  report.current = onGrants;
  const [prepared, setPrepared] = useState<Prepared | null>(null);
  const [confirmation, setConfirmation] = useState('');
  const [result, setResult] = useState<Result | null>(null);
  const [message, setMessage] = useState('');
  const [loaded, setLoaded] = useState(false);
  const [busy, setBusy] = useState(false);
  const [refresh, setRefresh] = useState(0);
  const active = useRef<AbortController | null>(null);

  useEffect(
    () => () => {
      active.current?.abort();
      release.current?.(true);
      release.current = null;
      outcome.current = null;
      if (active.current) onBusy?.(false);
    },
    [onBusy],
  );
  useEffect(() => {
    const c = new AbortController();
    setLoaded(false);
    setPrepared(null);
    setConfirmation('');
    getJson<Grant[]>(projectPath(project) + '/mcp-fixture/grants', c.signal)
      .then((items) => {
        if (!c.signal.aborted) {
          setGrants(items);
          report.current?.(items, true);
          setLoaded(true);
        }
      })
      .catch(() => {
        report.current?.([], false);
        if (!c.signal.aborted)
          setMessage(
            'MCP fixture readback unavailable. Check local feature availability and refresh.',
          );
      });
    return () => c.abort();
  }, [project, refresh, getJson]);

  const invalidate = () => {
    setPrepared(null);
    setConfirmation('');
  };
  const begin = (operation?: string, body?: object) => {
    if (active.current || mutationBlocked) return null;
    if (operation && body && claimOperation) {
      const admitted = claimOperation(operation, body);
      if (!admitted) return null;
      release.current = admitted.settle;
      outcome.current = admitted.readback;
    } else {
      const unlock = claim?.();
      if (claim && !unlock) return null;
      release.current = unlock ? () => unlock() : null;
      outcome.current = null;
    }
    onBusy?.(true);
    const c = new AbortController();
    active.current = c;
    setBusy(true);
    setMessage('');
    invalidate();
    return c;
  };
  const finish = (c: AbortController, uncertain = false) => {
    if (active.current === c) {
      active.current = null;
      release.current?.(uncertain || c.signal.aborted);
      release.current = null;
      outcome.current = null;
      setBusy(false);
      onBusy?.(false);
    }
  };
  const remember = (
    operation: Operation,
    body: Record<string, string>,
    value: Preview,
    details: string,
  ) => {
    const prefix = prefixes[operation];
    if (
      !value.confirmation?.startsWith(prefix) ||
      !/^[a-f0-9]{64}$/.test(value.confirmation.slice(prefix.length))
    )
      throw new Error('Invalid exact confirmation');
    setPrepared({ operation, body, phrase: value.confirmation, details });
  };

  async function previewGrant() {
    if (!loaded || busy) return;
    const c = begin();
    if (!c) return;
    const body = { grantId: newId() };
    try {
      const value = await post<Preview>(project, 'grants/preview', body, c.signal);
      if (!c.signal.aborted)
        remember(
          'grants/approve',
          body,
          value,
          [
            value.endpoint,
            value.role,
            value.purpose,
            value.tool,
            value.model + ' @ ' + value.modelDigest,
            'Schema SHA-256 ' + value.schemaSha256,
          ].join(' · '),
        );
    } catch {
      if (!c.signal.aborted) setMessage('Grant preview refused; no grant or inference submitted.');
    } finally {
      finish(c);
    }
  }

  async function previewRow(grant: Grant, run: boolean) {
    if (!loaded || busy || grant.revokedUtc || (run && grant.state !== 'Approved')) return;
    const c = begin();
    if (!c) return;
    const body = {
      grantId: grant.grantId,
      approvalSha256: grant.approvalSha256,
      ...(run ? { invocationId: newId() } : {}),
    };
    try {
      const value = await post<Preview>(
        project,
        run ? 'invocations/preview' : 'grants/revoke-preview',
        body,
        c.signal,
      );
      if (!c.signal.aborted)
        remember(
          run ? 'invocations/run' : 'grants/revoke',
          body,
          value,
          grant.endpoint +
            ' · ' +
            grant.model +
            ' @ ' +
            grant.modelDigest +
            ' · grant ' +
            grant.approvalSha256 +
            (run
              ? ' · ' +
                value.question +
                ' · invocation ' +
                value.invocationSha256 +
                ' · Two local model requests only.'
              : ' · Revoke current authority; retain receipt history.'),
        );
    } catch {
      if (!c.signal.aborted) setMessage('Preview refused; no operation submitted.');
    } finally {
      finish(c);
    }
  }

  async function submit() {
    if (!prepared || confirmation !== prepared.phrase || busy || !loaded || mutationBlocked) return;
    const exact = prepared;
    const c = begin(exact.operation, exact.body);
    if (!c) return;
    let unconfirmed = false;
    setResult(null);
    try {
      const reply = await post<Result | undefined>(
        project,
        exact.operation,
        { ...exact.body, confirmation: exact.phrase },
        c.signal,
      );
      if (c.signal.aborted) return;
      if (exact.operation === 'invocations/run') {
        if (!reply || reply.executionEnabled !== false) throw new Error('Invalid fixture result');
        setResult(reply);
      }
      if (outcome.current) await outcome.current(c.signal);
      if (c.signal.aborted) return;
      setMessage('Operation recorded. Refreshing durable grant and receipt state.');
      setRefresh((v) => v + 1);
    } catch {
      unconfirmed = true;
      if (!c.signal.aborted) {
        setMessage(
          'Operation refused, interrupted or response unavailable. Refresh durable state before any new request.',
        );
        setLoaded(false);
      }
    } finally {
      if (!c.signal.aborted) onChanged?.();
      finish(c, unconfirmed);
    }
  }

  return (
    <div className="knowledge-panel">
      <p>
        Qualification-only local read-only fixture. Fixed owner-configured endpoint; no general MCP
        access, source generation or execution. Each grant permits one separately confirmed
        invocation.
      </p>
      <div className="knowledge-actions">
        <button
          disabled={busy}
          onClick={() => {
            invalidate();
            setResult(null);
            setRefresh((v) => v + 1);
          }}
        >
          Refresh durable state
        </button>
        <button disabled={!loaded || busy || mutationBlocked} onClick={previewGrant}>
          Preview fixture grant
        </button>
        {busy && (
          <button
            onClick={() => {
              active.current?.abort();
              invalidate();
              setLoaded(false);
              setMessage('Request cancelled locally. Refresh durable state; no automatic retry.');
            }}
          >
            Cancel request
          </button>
        )}
      </div>
      {message && <p role="status">{message}</p>}
      {prepared && (
        <fieldset className="knowledge-confirmation" disabled={busy || mutationBlocked}>
          <legend>Exact owner confirmation</legend>
          <p>{prepared.details}</p>
          <pre>{prepared.phrase}</pre>
          <label>
            Owner confirmation{' '}
            <input
              value={confirmation}
              onChange={(e) => setConfirmation(e.target.value)}
              autoComplete="off"
            />
          </label>
          <button disabled={confirmation !== prepared.phrase} onClick={submit}>
            Confirm {prepared.operation}
          </button>
          <button onClick={invalidate}>Discard preview</button>
        </fieldset>
      )}
      <section>
        <h2>Project fixture grants</h2>
        {loaded && grants.length === 0 && <p>No MCP fixture grants.</p>}
        {grants.map((grant) => (
          <article className="knowledge-source" key={grant.grantId}>
            <h3>
              {grant.tool} · {grant.state}
              {grant.revokedUtc ? ' · Revoked' : ''}
            </h3>
            <p>
              {grant.endpoint} · {grant.role} · {grant.purpose}
            </p>
            <p>
              {grant.model} @ <code>{grant.modelDigest}</code>
            </p>
            <p>
              Grant <code>{grant.approvalSha256}</code> · Schema <code>{grant.schemaSha256}</code>
            </p>
            {grant.invocationId && (
              <details>
                <summary>Invocation receipts</summary>
                <dl>
                  {(
                    [
                      ['Invocation', grant.invocationId],
                      ['Invocation SHA-256', grant.invocationSha256],
                      ['Selection lease', grant.selectionLeaseId],
                      ['Selection SHA-256', grant.selectionSha256],
                      ['Argument SHA-256', grant.argumentSha256],
                      ['Result SHA-256', grant.resultSha256],
                      ['Continuation lease', grant.continuationLeaseId],
                      ['Continuation SHA-256', grant.continuationSha256],
                    ] as const
                  ).map(([label, value]) => (
                    <div key={label}>
                      <dt>{label}</dt>
                      <dd>
                        <code>{value ?? 'Not recorded'}</code>
                      </dd>
                    </div>
                  ))}
                </dl>
              </details>
            )}
            <div className="knowledge-actions">
              <button
                disabled={
                  !loaded ||
                  busy ||
                  mutationBlocked ||
                  !!grant.revokedUtc ||
                  grant.state !== 'Approved'
                }
                onClick={() => previewRow(grant, true)}
              >
                Preview fixture invocation
              </button>
              <button
                disabled={!loaded || busy || mutationBlocked || !!grant.revokedUtc}
                onClick={() => previewRow(grant, false)}
              >
                Preview revocation
              </button>
            </div>
          </article>
        ))}
      </section>
      {result && (
        <section>
          <h2>Returned fixture fact</h2>
          <pre>{result.fact}</pre>
          <p>
            Result SHA-256 <code>{result.resultSha256}</code>
          </p>
          <p>
            Selection lease <code>{result.selectionLeaseId}</code>
          </p>
          <p>
            Continuation lease <code>{result.continuationLeaseId}</code>
          </p>
          <p>
            Production execution remains disabled. Raw returned fact is not retained in the grant
            ledger.
          </p>
        </section>
      )}
    </div>
  );
}
