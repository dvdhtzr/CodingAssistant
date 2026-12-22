import { useEffect, useRef, useState } from 'react';
import { HubConnectionState } from '@microsoft/signalr';
import { createActivityConnection } from '../shared/activityConnection';
import { appendActivity, blankFeed, type Feed } from './model';
import type { ProductClient } from './client';

export type ActivityState = {
  projectId: string;
  feed: Feed;
  status: 'Connecting' | 'Catching up' | 'Live' | 'Degraded' | 'Stale';
  checkedUtc: string | null;
  epoch: number;
};
const blank = (id: string): ActivityState => ({
  projectId: id,
  feed: blankFeed(),
  status: 'Connecting',
  checkedUtc: null,
  epoch: 0,
});

// One connection and one serial cursor reader per authenticated product session.
// Project switches abort old reads, unwatch old scope, then watch the new scope.
// SignalR carries hints only; readback is authoritative, including missed hints.
export function useProductActivity(client: ProductClient, projectId: string): ActivityState {
  const [state, setState] = useState<ActivityState>(() => blank(projectId));
  const desired = useRef(projectId);
  const readAbort = useRef<AbortController | null>(null);
  const notify = useRef<() => void>(() => {});
  useEffect(() => {
    desired.current = projectId;
    readAbort.current?.abort();
    notify.current();
  }, [projectId]);

  useEffect(() => {
    let disposed = false,
      dirty = true,
      watched = '',
      current = blank('');
    let wake: (() => void) | undefined;
    const connection = createActivityConnection(client.token);
    const signal = () => {
      dirty = true;
      wake?.();
    };
    notify.current = signal;
    const publish = (next: ActivityState) => {
      current = next;
      if (!disposed && next.projectId === desired.current) setState(next);
    };
    connection.on('ActivityAvailable', (id: string) => {
      if (id === desired.current) signal();
    });
    connection.onclose(() => {
      watched = '';
      signal();
    });
    window.addEventListener('online', signal);

    const delay = (ms: number) =>
      new Promise<void>((resolve) => {
        const timer = window.setTimeout(done, ms);
        function done() {
          window.clearTimeout(timer);
          if (wake === done) wake = undefined;
          resolve();
        }
        wake = done;
      });

    async function loop() {
      while (!disposed) {
        dirty = false;
        const id = desired.current;
        if (current.projectId !== id) publish(blank(id));
        if (watched && watched !== id) {
          try {
            if (connection.state === HubConnectionState.Connected)
              await connection.invoke('Unwatch', watched);
          } catch {
            await connection.stop().catch(() => undefined);
          }
          watched = '';
        }
        if (disposed) return;
        if (!id || id !== desired.current) {
          if (!dirty) await delay(5000);
          continue;
        }
        const abort = new AbortController();
        readAbort.current = abort;
        try {
          const wasStale = current.status === 'Stale';
          let reconnected = false;
          if (watched !== id) {
            try {
              if (connection.state === HubConnectionState.Disconnected) await connection.start();
              if (disposed || id !== desired.current || abort.signal.aborted) continue;
              await connection.invoke('Watch', id);
              watched = id;
              reconnected = true;
            } catch {
              watched = '';
            }
          }
          if (disposed || id !== desired.current || abort.signal.aborted) continue;
          let feed = current.feed,
            changed = false,
            complete = false;
          // A routine check is not a change of state: announcing it would redraw every reader each
          // time. Stale also stays until a read succeeds.
          if (current.status === 'Connecting') publish({ ...current, status: 'Catching up' });
          for (let n = 0; n < 25; n++) {
            const page = appendActivity(feed, await client.activity(id, feed.cursor, abort.signal));
            if (disposed || id !== desired.current || abort.signal.aborted) break;
            feed = page.feed;
            changed ||= page.changed;
            complete = page.complete;
            if (complete) break;
          }
          if (disposed || id !== desired.current || abort.signal.aborted) continue;
          publish({
            projectId: id,
            feed,
            checkedUtc: new Date().toISOString(),
            epoch: current.epoch + (changed || wasStale || reconnected ? 1 : 0),
            status: !complete ? 'Catching up' : watched === id ? 'Live' : 'Degraded',
          });
          if (!complete) dirty = true;
        } catch {
          if (!disposed && id === desired.current && !abort.signal.aborted)
            publish({ ...current, status: 'Stale' });
          dirty = false;
        } finally {
          if (readAbort.current === abort) readAbort.current = null;
        }
        if (!disposed) await delay(dirty ? 150 : 5000);
      }
    }
    void loop();
    return () => {
      disposed = true;
      readAbort.current?.abort();
      wake?.();
      notify.current = () => {};
      window.removeEventListener('online', signal);
      void connection.stop().catch(() => undefined);
    };
  }, [client]);
  return state.projectId === projectId ? state : blank(projectId);
}
