import type { ReactNode } from 'react';

export type Option = { label: string; note: string; run: () => void; disabled?: boolean };
/** Everything else the owner can do now, next to the one main button. */
export function Options({ options }: { options: readonly Option[] }) {
  if (!options.length) return null;
  return (
    <div className="flow-options">
      <h4>Or do this instead</h4>
      <ul>
        {options.map((o) => (
          <li key={o.label}>
            <button type="button" disabled={o.disabled} onClick={o.run}>
              {o.label}
            </button>
            <span className="muted">{o.note}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

export type StepState = 'Finished' | 'Now' | 'Later' | 'Not needed';
export type Step = { name: string; state: StepState };
export function Steps({ steps }: { steps: readonly Step[] }) {
  return (
    <ol className="flow-steps" aria-label="Progress">
      {steps.map((s) => (
        <li key={s.name} data-state={s.state} aria-current={s.state === 'Now' ? 'step' : undefined}>
          <strong>{s.name}</strong> <span>{s.state}</span>
        </li>
      ))}
    </ol>
  );
}

/** The one step of a page: what it is, one main button, and what else the owner can do. */
export function StepCard({
  id,
  eyebrow = 'Next step',
  title,
  body,
  options = [],
  children,
}: {
  id?: string;
  eyebrow?: string;
  title: string;
  body?: ReactNode;
  options?: readonly Option[];
  children?: ReactNode;
}) {
  return (
    <section className="quality-next" id={id} tabIndex={-1} aria-label="Next step">
      <div>
        <p className="eyebrow">{eyebrow}</p>
        <h3>{title}</h3>
        {body && <p>{body}</p>}
        {children}
      </div>
      <Options options={options} />
    </section>
  );
}

/** Opens every fold around an element and moves there. Only for a click by the owner. */
export function reveal(id: string) {
  const target = document.getElementById(id);
  if (!target) return;
  for (let e: HTMLElement | null = target; e; e = e.parentElement)
    if (e instanceof HTMLDetailsElement) e.open = true;
  target.focus({ preventScroll: true });
  target.scrollIntoView({ block: 'start' });
}
