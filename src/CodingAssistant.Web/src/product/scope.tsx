import {
  createContext,
  useContext,
  useEffect,
  useMemo,
  useState,
  useCallback,
  useSyncExternalStore,
  type ReactNode,
} from 'react';
import type { ProductClient } from './client';
import type { Project } from './model';
import type { MutationLedger, MutationState } from './mutationLedger';

type Entry = {
  epoch: number;
  value: unknown;
  settled: boolean;
  error: string | null;
  abort: AbortController;
  users: number;
  promise: Promise<void>;
};
type Scope = {
  client: ProductClient;
  projectId: string;
  epoch: number;
  cache: Map<string, Entry>;
  invalidate: () => void;
  claimMutation: () => (() => void) | null;
  ledger: MutationLedger;
  mutationState: MutationState;
};
const Context = createContext<Scope | null>(null);

// One scoped cache, discarded when project or authenticated client changes.
// The event epoch invalidates read projections; it is not a server revision.
export function ProjectScope({
  client,
  projectId,
  epoch,
  ledger,
  children,
}: Omit<Scope, 'cache' | 'invalidate' | 'claimMutation' | 'mutationState'> & {
  children: ReactNode;
}) {
  // eslint-disable-next-line react-hooks/exhaustive-deps -- a new client or project must start with an empty cache
  const cache = useMemo(() => new Map<string, Entry>(), [client, projectId]);
  const [invalidations, setInvalidations] = useState(0);
  const invalidate = useCallback(() => setInvalidations((n) => n + 1), []);
  const snapshot = useCallback(() => ledger.snapshot(projectId), [ledger, projectId]);
  const mutationState = useSyncExternalStore(ledger.subscribe, snapshot, snapshot);
  const claimMutation = useCallback(() => {
    const claim = ledger.begin(projectId);
    return claim ? () => claim.settle(false) : null;
  }, [ledger, projectId]);
  const value = useMemo(
    () => ({
      client,
      projectId,
      epoch: epoch + invalidations,
      cache,
      invalidate,
      claimMutation,
      ledger,
      mutationState,
    }),
    [
      client,
      projectId,
      epoch,
      invalidations,
      cache,
      invalidate,
      claimMutation,
      ledger,
      mutationState,
    ],
  );
  return <Context.Provider value={value}>{children}</Context.Provider>;
}

export function useProjectScope(): Scope {
  const scope = useContext(Context);
  if (!scope) throw new Error('Missing product project scope');
  return scope;
}

type Query<T> = {
  projectId: string;
  key: string;
  epoch: number;
  value: T | null;
  loading: boolean;
  error: string | null;
};
export function useProjectQuery<T>(
  key: string,
  read: (client: ProductClient, id: string, signal: AbortSignal) => Promise<T>,
  enabled = true,
) {
  const { client, projectId, epoch, cache, invalidate } = useProjectScope();
  const [state, setState] = useState<Query<T>>({
    projectId,
    key,
    epoch,
    value: null,
    loading: true,
    error: null,
  });
  useEffect(() => {
    if (!enabled || !projectId) return;
    let entry = cache.get(key);
    // Share the in-flight read, not just its result. All consumers for this
    // exact project/client/key/epoch see the same validated response.
    if (!entry || entry.epoch !== epoch || entry.abort.signal.aborted) {
      const previous = entry?.value ?? null;
      const abort = new AbortController();
      const next: Entry = {
        epoch,
        value: previous,
        settled: false,
        error: null,
        abort,
        users: 0,
        promise: Promise.resolve(),
      };
      cache.set(key, next);
      next.promise = Promise.resolve()
        .then(() => read(client, projectId, abort.signal))
        .then((value) => {
          if (!abort.signal.aborted) {
            next.value = value;
            next.settled = true;
          }
        })
        .catch(() => {
          if (!abort.signal.aborted) {
            next.error = 'Unable to read saved project data.';
            next.settled = true;
          }
        });
      entry = next;
    }
    const current = entry;
    current.users++;
    let mounted = true;
    const publish = () => {
      if (mounted && !current.abort.signal.aborted)
        setState({
          projectId,
          key,
          epoch,
          value: current.value as T | null,
          loading: !current.settled,
          error: current.error,
        });
    };
    publish();
    if (!current.settled) void current.promise.then(publish);
    return () => {
      mounted = false;
      current.users--;
      if (current.users === 0 && !current.settled) {
        current.abort.abort();
        if (cache.get(key) === current) cache.delete(key);
      }
    };
  }, [client, projectId, key, epoch, cache, read, enabled]);
  const visible =
    enabled && state.projectId === projectId && state.key === key
      ? state
      : { projectId, key, epoch, value: null, loading: enabled, error: null };
  return {
    ...visible,
    loading: enabled && (visible.loading || state.epoch !== epoch),
    reload: invalidate,
  };
}

const readProject = (client: ProductClient, id: string, signal: AbortSignal): Promise<Project> =>
  client.project(id, signal);
export function useProjectRecord() {
  return useProjectQuery('project', readProject);
}
