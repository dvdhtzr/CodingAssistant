import { useState } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { record, text } from './planningModel';
import { policyView, nullable, id, digest, flag } from './engineeringModel';
import { safeInteger } from './model';
async function read(c: ProductClient, p: string, s: AbortSignal) {
  const [policy, repair] = await Promise.all([
    c.engineering('V9Delegation', p, s),
    c.engineering('V9LatestRepair', p, s),
  ]);
  const saved = nullable(record(policy).policy, (v) => policyView(v, p)),
    raw = nullable(record(repair).snapshot, record);
  if (raw && record(raw.snapshot).projectId !== p) throw Error('Wrong pending repair scope');
  const proposal = raw
    ? {
        id: id(raw.id),
        hash: digest(raw.proposalSha256),
        revision: safeInteger(raw.revision),
        state: text(raw.state, 80),
        current: flag(raw.current),
      }
    : null;
  return {
    policy: saved?.current && saved.status === 'Proposed' ? saved : null,
    proposal: proposal?.current ? proposal : null,
  };
}
function Items({
  onEngineering,
  onQuality,
  disabled,
}: {
  onEngineering: () => void;
  onQuality: () => void;
  disabled: boolean;
}) {
  const q = useProjectQuery('engineering-inbox', read);
  return (
    <>
      {q.error && <p role="alert">{q.error}</p>}
      {q.loading && <p role="status">Reading saved engineering decisions…</p>}
      {q.value?.policy && (
        <button disabled={disabled || q.loading || !!q.error} onClick={onEngineering}>
          Review delegation policy r{q.value.policy.revision}
        </button>
      )}
      {q.value?.proposal && (
        <button disabled={disabled || q.loading || !!q.error} onClick={onQuality}>
          Inspect repair proposal r{q.value.proposal.revision} · {q.value.proposal.state}
        </button>
      )}
      {q.value && !q.value.policy && !q.value.proposal && (
        <p>No current delegation or repair proposal in this readback.</p>
      )}
      <button disabled={disabled || q.loading} onClick={q.reload}>
        Refresh engineering decisions
      </button>
    </>
  );
}
export function EngineeringReviewInbox(props: {
  onEngineering: () => void;
  onQuality: () => void;
  disabled: boolean;
}) {
  const [open, setOpen] = useState(false);
  return (
    <div>
      <button disabled={props.disabled} onClick={() => setOpen((v) => !v)}>
        {open ? 'Hide' : 'Read'} engineering decisions
      </button>
      {open && <Items {...props} />}
    </div>
  );
}
