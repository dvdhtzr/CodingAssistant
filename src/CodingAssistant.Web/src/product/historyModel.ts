import type { Activity } from './model';

export type HistoryFilter = 'All' | 'Workflow' | 'Runs' | 'Resets' | 'Diagnostics';

/** Classifies only saved event metadata; no payload or protected content is inspected. */
export function historyFilterMatches(
  event: Pick<Activity, 'kind' | 'category' | 'label'>,
  filter: HistoryFilter,
): boolean {
  if (filter === 'All') return true;
  const text = `${event.kind} ${event.category} ${event.label}`.toLowerCase();
  if (filter === 'Runs') return /run|engineering|source|review|repair|task/.test(text);
  if (filter === 'Resets') return /reset|workflow reset/.test(text);
  if (filter === 'Diagnostics')
    return /diagnostic|failure|error|invalid|scope|stopped|rejected|timeout/.test(text);
  return /approval|plan|specification|interview|coordination|handoff|delegation|proposal/.test(
    text,
  );
}
