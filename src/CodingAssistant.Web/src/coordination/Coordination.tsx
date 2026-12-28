import { useEffect, useState } from 'react';
import { getJson, projectPath } from '../shared/api';
import {
  approveLineage,
  confirmationFor,
  previewLineage,
  validId,
  type LineageRequest,
  type LineageStatus,
  type Preview,
} from './lineageApi';

type Project = { id: string; title: string };
type Session = { id: string; current: boolean; binding: { runId: string; sourceSha256: string } };
type Proposal = {
  id: string;
  proposalSha256: string;
  triageSha256: string;
  revision: number;
  current: boolean;
  state: string;
  snapshot: { runId: string; sourceSha256: string };
  candidatePaths: string[];
};
type Delivery = {
  runId: string | null;
  blockers: string[];
  verified: boolean;
  deliveryAllowed: boolean;
  verification: { staticReviewStatus: string };
  repairLineage: { state: string; openConcerns: number } | null;
};
const compareStrings = (left: string, right: string) => (left < right ? -1 : left > right ? 1 : 0);

export function Coordination() {
  const [projects, setProjects] = useState<Project[]>([]);
  const [project, setProject] = useState('');
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const abort = new AbortController();
    getJson<Project[]>('/api/projects?limit=100', abort.signal)
      .then((items) => {
        if (!abort.signal.aborted) {
          const requested = new URLSearchParams(location.search).get('project');
          setProjects(items);
          setProject(
            requested === null
              ? (items[0]?.id ?? '')
              : (items.find((p) => p.id === requested)?.id ?? ''),
          );
        }
      })
      .catch(() => {
        if (!abort.signal.aborted) setFailed(true);
      });
    return () => abort.abort();
  }, []);
  return (
    <main className="workspace">
      <header className="topbar">
        <a href="/observatory" className="brand">
          Agent Observatory
        </a>
        <h1>Repair coordination</h1>
        <label>
          <span id="coordination-project-label">Project</span>{' '}
          <select
            aria-labelledby="coordination-project-label"
            value={project}
            onChange={(e) => setProject(e.target.value)}
          >
            <option value="">Select project</option>
            {projects.map((p) => (
              <option key={p.id} value={p.id}>
                {p.title}
              </option>
            ))}
          </select>
        </label>
      </header>
      {failed && <p role="alert">Project readback unavailable. No authorization was submitted.</p>}
      {project && <AuthorizationWorkspace key={project} project={project} />}
    </main>
  );
}

export function AuthorizationWorkspace({ project }: { project: string }) {
  const [session, setSession] = useState<Session | null>(null);
  const [proposal, setProposal] = useState<Proposal | null>(null);
  const [delivery, setDelivery] = useState<Delivery | null>(null);
  const [existing, setExisting] = useState<LineageStatus[]>([]);
  const [paths, setPaths] = useState<string[]>([]);
  const [budget, setBudget] = useState(1);
  const [additional, setAdditional] = useState(false);
  const [prepared, setPrepared] = useState<{ request: LineageRequest; preview: Preview } | null>(
    null,
  );
  const [confirmation, setConfirmation] = useState('');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [refresh, setRefresh] = useState(0);
  const [loaded, setLoaded] = useState(false);
  const root = projectPath(project);
  const invalidate = () => {
    setPrepared(null);
    setConfirmation('');
  };
  useEffect(() => {
    const abort = new AbortController();
    setLoaded(false);
    setSession(null);
    setProposal(null);
    setExisting([]);
    setDelivery(null);
    setPaths([]);
    setBudget(1);
    setAdditional(false);
    setPrepared(null);
    setConfirmation('');
    Promise.all([
      getJson<{ session: Session | null }>(root + '/collaboration/latest', abort.signal),
      getJson<{ snapshot: Proposal | null }>(root + '/repair-proposals/latest', abort.signal),
      getJson<Delivery>(root + '/delivery-evidence', abort.signal),
    ])
      .then(async ([s, p, d]) => {
        const ids = s.session
          ? (
              await getJson<{ authorizationIds: string[] }>(
                root + '/collaboration/' + s.session.id + '/lineage-repair',
                abort.signal,
              )
            ).authorizationIds
          : [];
        const statuses = await Promise.all(
          ids
            .filter(validId)
            .map((id) =>
              getJson<LineageStatus>(root + '/collaboration/lineage-repair/' + id, abort.signal),
            ),
        );
        if (abort.signal.aborted) return;
        setSession(s.session);
        setProposal(p.snapshot);
        setDelivery(d);
        setExisting(statuses);
        setLoaded(true);
      })
      .catch(() => {
        if (!abort.signal.aborted)
          setMessage('Readback unavailable. Refresh before attempting an approval.');
      });
    return () => abort.abort();
  }, [root, refresh]);
  const eligible =
    loaded &&
    session?.current &&
    proposal?.current &&
    proposal.state === 'Classified' &&
    proposal.snapshot.runId === session.binding.runId &&
    proposal.snapshot.sourceSha256 === session.binding.sourceSha256 &&
    existing.length === 0;
  async function preview() {
    if (!eligible || !session || !proposal || busy || paths.length < 1 || paths.length > 3) return;
    setBusy(true);
    invalidate();
    setMessage('');
    const request: LineageRequest = {
      authorizationId: crypto.randomUUID().replaceAll('-', ''),
      proposalId: proposal.id,
      proposalSha256: proposal.proposalSha256,
      triageSha256: proposal.triageSha256,
      triageRevision: proposal.revision,
      paths: [...paths].sort(compareStrings),
      maxAdmissions: budget,
      allowInScopeAdditionalConcerns: additional,
    };
    try {
      const value = await previewLineage(
        project,
        session.id,
        request,
        new AbortController().signal,
      );
      if (
        value.approval.scope.root.source.runId !== session.binding.runId ||
        value.approval.scope.root.source.sourceSha256 !== session.binding.sourceSha256
      )
        throw new Error('Preview source changed');
      setPrepared({ request, preview: value });
    } catch {
      setMessage('Preview refused or unavailable. No approval was submitted.');
    } finally {
      setBusy(false);
    }
  }
  async function approve() {
    if (
      !eligible ||
      !session ||
      !prepared ||
      busy ||
      confirmation !== confirmationFor(prepared.preview.approvalSha256)
    )
      return;
    setBusy(true);
    setMessage('');
    try {
      const value = await approveLineage(
        project,
        session.id,
        prepared.request,
        prepared.preview,
        confirmation,
        new AbortController().signal,
      );
      setExisting([value]);
      setMessage('Authorization recorded. No repair was admitted by this approval.');
    } catch {
      setLoaded(false);
      setMessage(
        'Approval result unconfirmed. Refresh to read durable state before taking further action.',
      );
    } finally {
      invalidate();
      setBusy(false);
    }
  }
  return (
    <section className="coordination-panel">
      <h2>Lineage authorization</h2>
      <button disabled={busy} onClick={() => setRefresh((n) => n + 1)}>
        Refresh durable state
      </button>
      {message && <p role="status">{message}</p>}
      {existing.map((status) => (
        <section key={status.approval.scope.root.grantId}>
          <h3>Authorization {status.approval.scope.root.grantId}</h3>
          <p>
            {status.revokedUtc ? 'Revoked' : status.current ? 'Current' : 'Not current'} ·{' '}
            {status.convergence?.state ?? status.refusal ?? 'Unavailable'}
          </p>
          <p>
            {status.admissions.length} consumed / {status.approval.scope.maxAdmissions} admissions.
            Additional in-scope concerns:{' '}
            {status.approval.scope.allowInScopeAdditionalConcerns
              ? 'Explicitly approved'
              : 'Not approved'}
            .
          </p>
          <p>
            First repair admission still requires a separate exact decision. Static evidence does
            not authorize execution or verify delivery.
          </p>
        </section>
      ))}
      {!eligible && existing.length === 0 && (
        <p>
          A current coordination session and fully classified current proposal are required. Start
          these through the existing owner workflow.
        </p>
      )}
      {eligible && proposal && (
        <fieldset disabled={busy}>
          <legend>Exact classified proposal {proposal.id}</legend>
          <p>Source {proposal.snapshot.sourceSha256}</p>
          {proposal.candidatePaths.map((path) => (
            <label key={path} className="coordination-choice">
              <input
                type="checkbox"
                checked={paths.includes(path)}
                disabled={!paths.includes(path) && paths.length >= 3}
                onChange={(e) => {
                  setPaths((previous) =>
                    e.target.checked ? [...previous, path] : previous.filter((p) => p !== path),
                  );
                  invalidate();
                }}
              />{' '}
              {path}
            </label>
          ))}
          <label className="coordination-choice">
            Maximum repair admissions{' '}
            <select
              value={budget}
              onChange={(e) => {
                setBudget(Number(e.target.value));
                invalidate();
              }}
            >
              {Array.from({ length: 8 }, (_, i) => i + 1).map((n) => (
                <option key={n}>{n}</option>
              ))}
            </select>
          </label>
          <label className="coordination-choice">
            <input
              type="checkbox"
              checked={additional}
              onChange={(e) => {
                setAdditional(e.target.checked);
                invalidate();
              }}
            />{' '}
            Allow newly discovered grounded blocking concerns on approved paths only
          </label>
          <p>
            This never expands file scope, budget, policy, approved plan, or execution permissions.
          </p>
          <button disabled={paths.length === 0} onClick={() => void preview()}>
            Preview exact authorization
          </button>
          {prepared && (
            <section>
              <h3>Review immutable scope</h3>
              <p>
                {prepared.request.paths.join(', ')} · {prepared.request.maxAdmissions} admissions ·
                additional concerns{' '}
                {prepared.request.allowInScopeAdditionalConcerns
                  ? 'allowed within scope'
                  : 'not allowed'}
              </p>
              <p>
                Approval digest: <code>{prepared.preview.approvalSha256}</code>
              </p>
              <p>
                Type the exact confirmation:{' '}
                <code>{confirmationFor(prepared.preview.approvalSha256)}</code>
              </p>
              <label className="coordination-choice">
                Owner confirmation{' '}
                <input
                  value={confirmation}
                  onChange={(e) => setConfirmation(e.target.value)}
                  autoComplete="off"
                />
              </label>
              <button
                disabled={confirmation !== confirmationFor(prepared.preview.approvalSha256)}
                onClick={() => void approve()}
              >
                Approve lineage authorization
              </button>
            </section>
          )}
        </fieldset>
      )}
      <h2>Delivery evidence</h2>
      {delivery && (
        <section>
          <p>
            Run: {delivery.runId ?? 'None'} · {delivery.verification.staticReviewStatus}
          </p>
          <p>
            Delivery {delivery.deliveryAllowed ? 'allowed' : 'blocked'};{' '}
            {delivery.verified ? 'verified' : 'not verified'}.
          </p>
          {delivery.repairLineage && (
            <p>
              Lineage: {delivery.repairLineage.state}, {delivery.repairLineage.openConcerns} open
              concerns.
            </p>
          )}
          <ul>
            {delivery.blockers.map((blocker) => (
              <li key={blocker}>{blocker}</li>
            ))}
          </ul>
        </section>
      )}
    </section>
  );
}
