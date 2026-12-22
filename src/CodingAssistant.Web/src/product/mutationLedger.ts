// Browser-session coordination only. No persisted consent, no mutation replay,
// no new Host authority. A project keeps its exact original readback callback
// when a workroom is unmounted or the Studio reconnects.
export type MutationState = 'idle' | 'busy' | 'uncertain';
export type OutcomeReader = (signal: AbortSignal) => Promise<unknown>;
type Claim = { reader: OutcomeReader | null; settle: (uncertain: boolean) => void };
type Entry = {
  state: 'busy' | 'uncertain';
  token: symbol;
  reader: OutcomeReader | null;
  reading: boolean;
};
export function createMutationLedger() {
  const projects = new Map<string, Entry>();
  const listeners = new Set<() => void>();
  const publish = () => {
    for (const listener of listeners) listener();
  };
  const subscribe = (listener: () => void) => {
    listeners.add(listener);
    return () => {
      listeners.delete(listener);
    };
  };
  const snapshot = (project: string): MutationState => projects.get(project)?.state ?? 'idle';
  /** Busy only because saved state is being read again; nothing was started. */
  const rereading = (project: string): boolean => {
    const entry = projects.get(project);
    return entry?.state === 'busy' && entry.reading;
  };
  function acquire(
    project: string,
    reader: OutcomeReader | null,
    reconcile: boolean,
  ): Claim | null {
    if (!project) return null;
    const previous = projects.get(project);
    if (previous?.state === 'busy' || (previous?.state === 'uncertain' && !reconcile)) return null;
    // A different workroom's generic refresh is not sufficient to release an
    // uncertain operation. Reconciliation uses the exact original reader.
    const exact = previous?.state === 'uncertain' ? previous.reader : reader;
    const token = Symbol();
    projects.set(project, { state: 'busy', token, reader: exact, reading: reconcile });
    publish();
    return {
      reader: exact,
      settle(uncertain) {
        if (projects.get(project)?.token !== token) return;
        if (uncertain && exact)
          projects.set(project, {
            state: 'uncertain',
            token: Symbol(),
            reader: exact,
            reading: false,
          });
        else projects.delete(project);
        publish();
      },
    };
  }
  return {
    snapshot,
    rereading,
    subscribe,
    begin: (project: string, reader: OutcomeReader | null = null) =>
      acquire(project, reader, false),
    reconcile: (project: string, reader: OutcomeReader) => acquire(project, reader, true),
  };
}
export type MutationLedger = ReturnType<typeof createMutationLedger>;
