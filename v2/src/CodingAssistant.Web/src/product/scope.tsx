import { createContext, useContext, useEffect, useMemo, useState, useCallback, useSyncExternalStore, type ReactNode } from 'react';
import type { ProductClient } from './client';
import type { Project } from './model';
import type { MutationLedger, MutationState } from './mutationLedger';

type Entry = { epoch: number; value: unknown };
type Scope = { client: ProductClient; projectId: string; epoch: number; cache: Map<string, Entry>; invalidate: () => void; claimMutation: () => (() => void) | null; ledger:MutationLedger; mutationState:MutationState };
const Context = createContext<Scope | null>(null);

// One scoped cache, discarded when project or authenticated client changes.
// The event epoch invalidates read projections; it is not a server revision.
export function ProjectScope({ client, projectId, epoch, ledger, children }: Omit<Scope, 'cache' | 'invalidate' | 'claimMutation' | 'mutationState'> & { children: ReactNode }) {
  const cache = useMemo(() => new Map<string, Entry>(), [client, projectId]);
  const [invalidations,setInvalidations]=useState(0);
  const invalidate=useCallback(()=>setInvalidations(n=>n+1),[]);
  const snapshot=useCallback(()=>ledger.snapshot(projectId),[ledger,projectId]);
  const mutationState=useSyncExternalStore(ledger.subscribe,snapshot,snapshot);
  const claimMutation=useCallback(()=>{
    const claim=ledger.begin(projectId);
    return claim?()=>claim.settle(false):null;
  },[ledger,projectId]);
  const value = useMemo(() => ({ client, projectId, epoch: epoch + invalidations, cache, invalidate, claimMutation, ledger, mutationState }), [client, projectId, epoch, invalidations, cache, invalidate, claimMutation, ledger, mutationState]);
  return <Context.Provider value={value}>{children}</Context.Provider>;
}

export function useProjectScope(): Scope {
  const scope = useContext(Context);
  if (!scope) throw new Error('Missing product project scope');
  return scope;
}

type Query<T> = { projectId: string; key: string; epoch: number; refresh: number; value: T | null; loading: boolean; error: string | null };
export function useProjectQuery<T>(key: string, read: (client: ProductClient, id: string, signal: AbortSignal) => Promise<T>) {
  const { client, projectId, epoch, cache } = useProjectScope();
  const [refresh, setRefresh] = useState(0);
  const [state, setState] = useState<Query<T>>({ projectId, key, epoch, refresh, value: null, loading: true, error: null });
  useEffect(() => {
    const abort = new AbortController();
    const cached = cache.get(key);
    if (cached?.epoch === epoch && refresh === 0) {
      setState({ projectId, key, epoch, refresh, value: cached.value as T, loading: false, error: null });
      return;
    }
    setState({ projectId, key, epoch, refresh, value: cached ? cached.value as T : null, loading: true, error: null });
    void read(client, projectId, abort.signal).then(value => {
      if (abort.signal.aborted) return;
      cache.set(key, { epoch, value });
      setState({ projectId, key, epoch, refresh, value, loading: false, error: null });
    }).catch(() => {
      if (!abort.signal.aborted) setState({ projectId, key, epoch, refresh, value: cached ? cached.value as T : null,
        loading: false, error: 'Unable to read saved project data.' });
    });
    return () => abort.abort();
  }, [client, projectId, key, epoch, cache, read, refresh]);
  const visible = state.projectId === projectId && state.key === key ? state :
    { projectId, key, value: null, loading: true, error: null };
  return { ...visible, loading: visible.loading || state.epoch !== epoch || state.refresh !== refresh, reload: () => setRefresh(n => n + 1) };
}

const readProject = (client: ProductClient, id: string, signal: AbortSignal): Promise<Project> => client.project(id, signal);
export function useProjectRecord() { return useProjectQuery('project', readProject); }
