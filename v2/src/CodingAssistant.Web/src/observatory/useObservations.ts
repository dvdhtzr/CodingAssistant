import { useEffect, useState } from 'react';
import { HubConnectionState } from '@microsoft/signalr';
import { getJson, projectPath } from '../shared/api';
import { createActivityConnection } from '../shared/activityConnection';
import { appendPage, emptyFeed, pageSize, retainedLimit, type ActivityPage, type Feed, type Lease, type RoleModel } from './observation';

export type ConnectionState = 'Connecting' | 'Catching up' | 'Live' | 'Degraded' | 'Stale';
export interface ObservationSnapshot {
  projectId: string; feed: Feed; leases: Lease[]; links: ReadonlyMap<string, Lease>;
  models: RoleModel[]; status: ConnectionState; checkedUtc: string | null;
}
// Fixed minimum interval between reconciliation starts: bursts cannot postpone readback
// indefinitely, and each durable event remains available by cursor.
const readbackIntervalMs = 150;
const metadataIntervalMs = 5000;
const blank = (projectId: string): ObservationSnapshot => ({
  projectId, feed: emptyFeed(), leases: [], links: new Map(), models: [], status: 'Connecting', checkedUtc: null,
});

// One serial readback loop and one connection per selected project. Subscribe before readback.
// A periodic reconciliation also covers a committed event whose notification was lost.
export function useObservations(projectId: string): ObservationSnapshot {
  const [snapshot, setSnapshot] = useState<ObservationSnapshot>(() => blank(projectId));
  useEffect(() => {
    let current = blank(projectId);
    setSnapshot(current);
    if (!projectId) return;
    const abort = new AbortController();
    const connection = createActivityConnection();
    let subscribed = false;
    let dirty = true;
    let nextReadback = 0;
    let lastLeaseRead = -Infinity;
    let lastModelRead = -Infinity;
    let leaseRefreshRequired = true;
    let wake: (() => void) | undefined;
    const signal = () => { dirty = true; wake?.(); };
    const publish = (change: Partial<ObservationSnapshot>) => {
      current = { ...current, ...change };
      if (!abort.signal.aborted) setSnapshot(current);
    };
    // A restored network should reconcile immediately rather than wait out the fallback interval.
    window.addEventListener('online', signal);
    connection.on('ActivityAvailable', (id: string) => { if (id === projectId) signal(); });
    connection.onclose(() => { subscribed = false; publish({ status: 'Stale' }); signal(); });

    async function wait() {
      if (dirty || abort.signal.aborted) return;
      await new Promise<void>(resolve => {
        const timer = window.setTimeout(done, 5000);
        function done() { window.clearTimeout(timer); wake = undefined; resolve(); }
        wake = done;
      });
    }

    async function run() {
      const path = projectPath(projectId);
      while (!abort.signal.aborted) {
        const delay = nextReadback - performance.now();
        if (delay > 0) {
          await new Promise<void>(resolve => {
            const timer = window.setTimeout(done, delay);
            function done() {
              window.clearTimeout(timer);
              abort.signal.removeEventListener('abort', done);
              resolve();
            }
            // Only disposal cancels the throttle; ordinary hints just set dirty.
            abort.signal.addEventListener('abort', done, { once: true });
          });
        }
        if (abort.signal.aborted) return;
        nextReadback = performance.now() + readbackIntervalMs;
        dirty = false;
        try {
          if (!subscribed) {
            publish({ status: current.checkedUtc ? 'Stale' : 'Connecting' });
            try {
              if (connection.state === HubConnectionState.Disconnected) await connection.start();
              if (abort.signal.aborted) return;
              await connection.invoke('Watch', projectId);
              subscribed = true;
              leaseRefreshRequired = true;
              lastModelRead = -Infinity;
            } catch {
              subscribed = false;
            }
          }
          if (abort.signal.aborted) return;
          if (current.status !== 'Live') publish({ status: 'Catching up' });
          let feed = current.feed;
          let complete = false;
          // Bound each batch even if the producer is continuously writing.
          for (let i = 0; i < 50 && !abort.signal.aborted; i++) {
            const page = await getJson<ActivityPage>(path + '/activity?after=' + feed.cursor + '&limit=' + pageSize, abort.signal);
            const next = appendPage(feed, page);
            if (page.events.some(event => event.kind.startsWith('Ollama'))) leaseRefreshRequired = true;
            feed = next;
            if (i === 0 || i % 10 === 9) publish({ feed });
            if (page.events.length < pageSize) { complete = true; break; }
          }
          if (abort.signal.aborted) return;
          // Ordinary job and team events do not invalidate model or inference metadata.
          // Refresh leases on provider events immediately within the bounded readback;
          // periodic reconciliation also recovers missed notifications and model changes.
          let { leases, links, models } = current;
          if (leaseRefreshRequired || performance.now() - lastLeaseRead >= metadataIntervalMs) {
            leases = (await getJson<{ leases: Lease[] }>(path + '/inference-leases?limit=200', abort.signal)).leases;
            const updated = new Map(links);
            for (const lease of leases) { updated.delete(lease.id); updated.set(lease.id, lease); }
            while (updated.size > retainedLimit) updated.delete(updated.keys().next().value!);
            links = updated;
            leaseRefreshRequired = false;
            lastLeaseRead = performance.now();
          }
          if (performance.now() - lastModelRead >= metadataIntervalMs) {
            models = (await getJson<{ agents: RoleModel[] }>(path + '/agent-models', abort.signal)).agents;
            lastModelRead = performance.now();
          }
          publish({ feed, leases, links, models, checkedUtc: new Date().toISOString(),
            status: !complete || dirty ? 'Catching up' : subscribed ? 'Live' : 'Degraded' });
          if (!complete) dirty = true;
        } catch {
          leaseRefreshRequired = true;
          lastModelRead = -Infinity;
          if (!abort.signal.aborted) publish({ status: 'Stale' });
          // Do not hot-loop on failure even if a burst of hints arrived.
          dirty = false;
        }
        await wait();
      }
    }
    void run();
    return () => {
      abort.abort();
      window.removeEventListener('online', signal);
      wake?.();
      void connection.stop().catch(() => undefined);
    };
  }, [projectId]);
  return snapshot.projectId === projectId ? snapshot : blank(projectId);
}
