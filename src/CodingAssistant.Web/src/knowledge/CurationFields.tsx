import { useEffect, useRef, useState } from 'react';
import { getJson } from '../shared/api';
import { knowledgePath } from './knowledgeApi';

type Pointer = { sequence: number; eventSha256: string };
type Evidence = Pointer & { kind: string; actor: string; sourceSha256: string };
export type Provenance = {
  origin: number;
  claim: number;
  locator: string;
  revision: string;
  license: string;
  reviewedOn: string;
  reviewBy: string;
  limitations: string;
  purposes: number[];
  evidence: Pointer[];
};

const purposes = [
  'Product Owner — requirements',
  'Solution Architect — architecture',
  'Technical Lead — planning',
  'Software Engineer — implementation',
  'Lead Software Engineer — independent review',
  'QA Engineer — independent review',
];
export const emptyProvenance = (): Provenance => ({
  origin: 0,
  claim: 0,
  locator: '',
  revision: '',
  license: '',
  reviewedOn: '',
  reviewBy: '',
  limitations: '',
  purposes: [],
  evidence: [],
});

export function CurationFields({
  project,
  value,
  change,
  read = getJson,
}: {
  project: string;
  value: Provenance;
  change: (next: Provenance) => void;
  read?: typeof getJson;
}) {
  const [sequence, setSequence] = useState('');
  const [evidence, setEvidence] = useState<Evidence | null>(null);
  const [message, setMessage] = useState('');
  const pending = useRef<AbortController | null>(null);
  useEffect(() => () => pending.current?.abort(), []);
  const patch = (next: Partial<Provenance>) => change({ ...value, ...next });
  async function inspect() {
    const n = Number(sequence);
    if (!Number.isSafeInteger(n) || n <= 0) return;
    pending.current?.abort();
    const c = new AbortController();
    pending.current = c;
    setEvidence(null);
    setMessage('');
    try {
      const row = await read<Evidence>(
        knowledgePath(project) + '/curation/evidence?sequence=' + n,
        c.signal,
      );
      if (!c.signal.aborted && row.sequence === n && /^[a-f0-9]{64}$/.test(row.eventSha256))
        setEvidence(row);
    } catch {
      if (!c.signal.aborted) setMessage('Event unavailable or not eligible for evidence readback.');
    }
  }
  return (
    <div className="knowledge-source">
      <p>
        Owner-attested reference metadata. Locators are never fetched. Approval grants context use
        only, not tool or work permissions.
      </p>
      <label>
        Source class{' '}
        <select
          value={value.origin}
          onChange={(e) => {
            const origin = Number(e.target.value);
            patch({ origin, claim: origin === 2 ? 1 : 0, purposes: [], evidence: [] });
            setEvidence(null);
          }}
        >
          <option value={0}>Authoritative technical documentation</option>
          <option value={1}>Project reference</option>
          <option value={2}>Institutional learning</option>
        </select>
      </label>
      {value.origin === 2 && (
        <label>
          Claim class{' '}
          <select value={value.claim} onChange={(e) => patch({ claim: Number(e.target.value) })}>
            <option value={1}>Observation</option>
            <option value={2}>Hypothesis</option>
            <option value={3}>Accepted decision</option>
          </select>
        </label>
      )}
      <label>
        Source locator{' '}
        <input
          maxLength={512}
          value={value.locator}
          onChange={(e) => patch({ locator: e.target.value })}
        />
      </label>
      <label>
        {value.origin === 0 ? 'Document version' : 'Exact revision SHA-256'}{' '}
        <input
          maxLength={160}
          value={value.revision}
          onChange={(e) => patch({ revision: e.target.value })}
        />
      </label>
      <label>
        License / permitted use{' '}
        <input
          maxLength={120}
          value={value.license}
          onChange={(e) => patch({ license: e.target.value })}
        />
      </label>
      <label>
        Reviewed on{' '}
        <input
          type="date"
          value={value.reviewedOn}
          onChange={(e) => patch({ reviewedOn: e.target.value })}
        />
      </label>
      <label>
        Review by{' '}
        <input
          type="date"
          value={value.reviewBy}
          onChange={(e) => patch({ reviewBy: e.target.value })}
        />
      </label>
      <label>
        Limitations{' '}
        <input
          maxLength={512}
          value={value.limitations}
          onChange={(e) => patch({ limitations: e.target.value })}
        />
      </label>
      <p>Explicit role purposes</p>
      {purposes.map((label, i) => (
        <label key={i}>
          <input
            type="checkbox"
            disabled={value.origin === 2 && i >= 4}
            checked={value.purposes.includes(i)}
            onChange={(e) =>
              patch({
                purposes: e.target.checked
                  ? [...value.purposes, i].sort((a, b) => a - b)
                  : value.purposes.filter((p) => p !== i),
              })
            }
          />
          {label}
        </label>
      ))}
      {value.origin === 2 && (
        <div>
          <p>
            Attach durable same-project review evidence by activity sequence. Accepted decisions
            also require recorded owner decision evidence. Historical learning is not independent
            review evidence or runtime verification.
          </p>
          <label>
            Activity sequence{' '}
            <input
              value={sequence}
              onChange={(e) => {
                setSequence(e.target.value);
                setEvidence(null);
                pending.current?.abort();
              }}
            />
          </label>
          <button type="button" onClick={() => void inspect()}>
            Inspect evidence event
          </button>
          {message && <p role="status">{message}</p>}
          {evidence && (
            <div>
              <p>
                {evidence.kind} · {evidence.actor} · <code>{evidence.sourceSha256}</code>
              </p>
              <code>{evidence.eventSha256}</code>
              <button
                type="button"
                disabled={
                  value.evidence.length >= 8 ||
                  value.evidence.some((p) => p.sequence === evidence.sequence)
                }
                onClick={() =>
                  patch({
                    evidence: [
                      ...value.evidence,
                      { sequence: evidence.sequence, eventSha256: evidence.eventSha256 },
                    ].sort((a, b) => a.sequence - b.sequence),
                  })
                }
              >
                Attach exact event
              </button>
            </div>
          )}
          {value.evidence.map((p) => (
            <div key={p.sequence}>
              Event {p.sequence} · <code>{p.eventSha256}</code>
              <button
                type="button"
                onClick={() =>
                  patch({ evidence: value.evidence.filter((e) => e.sequence !== p.sequence) })
                }
              >
                Remove
              </button>
            </div>
          ))}
        </div>
      )}
      <small>
        Host rechecks exact metadata, freshness and evidence before approval and retrieval.
      </small>
    </div>
  );
}
