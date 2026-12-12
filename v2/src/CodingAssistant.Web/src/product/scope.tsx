import { createContext, useContext, useEffect, useMemo, useState, useCallback, type ReactNode } from 'react';
import type { ProductClient } from './client';
import type { Project } from './model';

type Entry = { epoch: number; value: unknown };
type Scope = { client: ProductClient; projectId: string; epoch: number; cache: Map<string, Entry>; invalidate: () => void };
const Context = createContext<Scope | null>(null);

// One scoped cache, discarded when project or authenticated client changes.
// The event epoch invalidates read projections; it is not a server revision.
export function ProjectScope({ client, projectId, epoch, children }: Omit<Scope, 'cache' | 'invalidate'> & { children: ReactNode }) {
  const cache = useMemo(() => new Map<string, Entry>(), [client, projectId]);
  const [invalidations,setInvalidations]=useState(0);
  const invalidate=useCallback(()=>{cache.clear();setInvalidations(n=>n+1);},[cache]);
  const value = useMemo(() => ({ client, projectId, epoch: epoch + invalidations, cache, invalidate }), [client, projectId, epoch, invalidations, cache, invalidate]);
  return <Context.Provider value={value}>{children}</Context.Provider>;
}

export function useProjectScope(): Scope {
  const scope = useContext(Context);
  if (!scope) throw new Error('Missing product project scope');
  return scope;
}

type Query<T> = { projectId: string; key: string; value: T | null; loading: boolean; error: string | null };
export function useProjectQuery<T>(key: string, read: (client: ProductClient, id: string, signal: AbortSignal) => Promise<T>) {
  const { client, projectId, epoch, cache } = useProjectScope();
  const [state, setState] = useState<Query<T>>({ projectId, key, value: null, loading: true, error: null });
  const [refresh, setRefresh] = useState(0);
  useEffect(() => {
    const abort = new AbortController();
    const cached = cache.get(key);
    if (cached?.epoch === epoch && refresh === 0) {
      setState({ projectId, key, value: cached.value as T, loading: false, error: null });
      return;
    }
    setState({ projectId, key, value: cached ? cached.value as T : null, loading: true, error: null });
    void read(client, projectId, abort.signal).then(value => {
      if (abort.signal.aborted) return;
      cache.set(key, { epoch, value });
      setState({ projectId, key, value, loading: false, error: null });
    }).catch(() => {
      if (!abort.signal.aborted) setState({ projectId, key, value: cached ? cached.value as T : null,
        loading: false, error: 'Unable to read saved project data.' });
    });
    return () => abort.abort();
  }, [client, projectId, key, epoch, cache, read, refresh]);
  const visible = state.projectId === projectId && state.key === key ? state :
    { projectId, key, value: null, loading: true, error: null };
  return { ...visible, reload: () => setRefresh(n => n + 1) };
}

const readProject = (client: ProductClient, id: string, signal: AbortSignal): Promise<Project> => client.project(id, signal);
export function useProjectRecord() { return useProjectQuery('project', readProject); }
