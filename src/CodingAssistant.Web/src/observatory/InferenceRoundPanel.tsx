import { inferenceRound, type Confidence, type FactSection } from './observability';
import type { ActivityEvent, ContextManifest, Lease, ProviderMetadata } from './observation';

/** The compact readback for one inference round.
 *
 * Every row says how well the fact is known, so a number the provider counted and a
 * number nobody has are never read the same way. The detail below this panel still holds
 * the full operational record; this is the summary, not a second source of truth. */
export function InferenceRoundPanel({
  event,
  provider,
  context,
  lease,
}: {
  event: ActivityEvent;
  provider: ProviderMetadata | null;
  context: ContextManifest | null;
  lease: Lease | undefined;
}) {
  const sections: FactSection[] = inferenceRound(event, provider, context, lease);
  return (
    <section className="round-readback" aria-label="Inference round readback">
      <h3>
        Inference round <span className="round-seq">#{event.sequence}</span>
      </h3>
      <p className="notice">
        Each line is marked with how it is known. OBSERVED was recorded by the host or the provider;
        DERIVED was calculated from what was recorded; UNAVAILABLE is not exposed and is not guessed
        at.
      </p>
      {sections.map((section) => (
        <section className="round-section" key={section.title} aria-label={section.title}>
          <h4>{section.title}</h4>
          <dl>
            {section.facts.map((fact) => (
              <div key={fact.name} data-status={fact.status}>
                <dt>{fact.name}</dt>
                <dd>
                  <span className="round-value">{fact.value ?? '—'}</span>
                  <span className="round-status" data-status={fact.status}>
                    <span aria-hidden="true" className="round-mark">
                      {mark[fact.status]}
                    </span>
                    {fact.status}
                  </span>
                  {fact.note && <small className="round-note">{fact.note}</small>}
                </dd>
              </div>
            ))}
          </dl>
        </section>
      ))}
    </section>
  );
}

/** A non-colour signal for each status, so the label never depends on colour alone. */
const mark: Record<Confidence, string> = {
  OBSERVED: '●',
  DERIVED: '◑',
  ESTIMATED: '≈',
  UNAVAILABLE: '○',
  'NOT APPLICABLE': '—',
  'REQUIRES VERIFICATION': '?',
};
